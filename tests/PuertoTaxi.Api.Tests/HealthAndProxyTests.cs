using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using PuertoTaxi.Api.Data;
using PuertoTaxi.Api.Security;
using PuertoTaxi.Api.Services;
using Xunit;

namespace PuertoTaxi.Api.Tests;

/// <summary>
/// Lote 8: /health es liveness sin SQL, /health/ready valida la BD,
/// ClientIdentity agrupa IPv6 /64 y ForwardedHeaders respeta ProxyOptions.
/// </summary>
public class HealthAndProxyTests
{
    // Factory con la BD apuntando a un puerto local cerrado: el host arranca
    // (en Testing no migra ni siembra) pero cualquier consulta SQL falla.
    private sealed class UnavailableDatabaseFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");

            builder.ConfigureServices(services =>
            {
                var toRemove = services
                    .Where(d => d.ServiceType == typeof(DbContextOptions<AppDbContext>)
                             || d.ServiceType == typeof(DbContextOptions)
                             || d.ServiceType == typeof(AppDbContext))
                    .ToList();
                foreach (var descriptor in toRemove)
                    services.Remove(descriptor);

                var maintenance = services
                    .Where(d => d.ServiceType == typeof(IHostedService)
                             && d.ImplementationType == typeof(MaintenanceService))
                    .ToList();
                foreach (var descriptor in maintenance)
                    services.Remove(descriptor);

                const string unavailable =
                    "Server=127.0.0.1,1;Database=PuertoTaxiTests_Unavailable;" +
                    "User Id=sa;Password=NoImporta.123;TrustServerCertificate=True;" +
                    "Encrypt=False;Connect Timeout=1";

                services.AddDbContext<AppDbContext>(o => o.UseSqlServer(unavailable));
            });
        }
    }

    [Fact]
    public async Task Health_es_liveness_sin_consultar_sql()
    {
        await using var factory = new UnavailableDatabaseFactory();
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var health = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Equal("Healthy", (await health.Content.ReadAsStringAsync()).Trim());

        // /health/ready sí consulta SQL y debe reflejar la BD caída.
        var ready = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
    }

    [Fact]
    public void ClientIdentity_agrupa_ipv6_por_prefijo_64()
    {
        static string KeyFor(string ip)
        {
            var ctx = new DefaultHttpContext();
            ctx.Connection.RemoteIpAddress = IPAddress.Parse(ip);
            return ClientIdentity.Key(ctx);
        }

        Assert.Equal("203.0.113.10", KeyFor("203.0.113.10"));
        Assert.Equal("203.0.113.10", KeyFor("::ffff:203.0.113.10"));

        var a = KeyFor("2001:db8:abcd:12::1");
        var b = KeyFor("2001:db8:abcd:12:ffff:ffff:ffff:ffff");
        var c = KeyFor("2001:db8:abcd:13::1");

        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.EndsWith("/64", a);
    }

    [Fact]
    public void ForwardedHeaders_usa_ProxyOptions_cuando_esta_habilitado()
    {
        var services = new ServiceCollection();
        ForwardedHeadersSetup.Configure(services, new PuertoTaxi.Api.Configuration.ProxyOptions
        {
            Enabled = true,
            KnownProxies = [" 127.0.0.1 ", "::1"],
            KnownNetworks = ["10.0.0.0/8", "2001:db8::/32"],
            ForwardLimit = 2
        });

        var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value;

        Assert.Equal(2, options.ForwardLimit);
        Assert.Contains(IPAddress.Loopback, options.KnownProxies);
        Assert.Contains(IPAddress.IPv6Loopback, options.KnownProxies);
        Assert.Equal(ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto, options.ForwardedHeaders);
        Assert.Contains(options.KnownIPNetworks, n =>
            n.BaseAddress.Equals(IPAddress.Parse("10.0.0.0")) && n.PrefixLength == 8);
        Assert.Contains(options.KnownIPNetworks, n =>
            n.BaseAddress.Equals(IPAddress.Parse("2001:db8::")) && n.PrefixLength == 32);
    }

    [Fact]
    public void Proxy_deshabilitado_no_configura_ForwardedHeaders()
    {
        var services = new ServiceCollection();
        ForwardedHeadersSetup.Configure(services, new PuertoTaxi.Api.Configuration.ProxyOptions
        {
            Enabled = false
        });

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IConfigureOptions<ForwardedHeadersOptions>));
    }

    [Theory]
    [InlineData("no-es-ip")]
    [InlineData("10.0.0.0/8")]
    public void Proxy_rechaza_KnownProxies_que_no_son_IP_literal(string invalida)
    {
        var services = new ServiceCollection();
        var ex = Assert.Throws<InvalidOperationException>(() =>
            ForwardedHeadersSetup.Configure(services, new PuertoTaxi.Api.Configuration.ProxyOptions
            {
                Enabled = true,
                KnownProxies = [invalida]
            }));
        Assert.Contains("Proxy:KnownProxies", ex.Message);
    }

    [Theory]
    [InlineData("no-es-red")]
    [InlineData("10.0.0.0/33")]
    public void Proxy_rechaza_KnownNetworks_invalidas(string invalida)
    {
        var services = new ServiceCollection();
        var ex = Assert.Throws<InvalidOperationException>(() =>
            ForwardedHeadersSetup.Configure(services, new PuertoTaxi.Api.Configuration.ProxyOptions
            {
                Enabled = true,
                KnownNetworks = [invalida]
            }));
        Assert.Contains("Proxy:KnownNetworks", ex.Message);
    }

    [Fact]
    public void Proxy_habilitado_exige_al_menos_un_proxy_o_red()
    {
        var services = new ServiceCollection();
        var ex = Assert.Throws<InvalidOperationException>(() =>
            ForwardedHeadersSetup.Configure(services, new PuertoTaxi.Api.Configuration.ProxyOptions
            {
                Enabled = true,
                KnownProxies = ["  "],
                KnownNetworks = []
            }));
        Assert.Contains("Proxy:KnownProxies o Proxy:KnownNetworks", ex.Message);
    }
}
