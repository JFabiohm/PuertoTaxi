using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PuertoTaxi.Api.Data;
using PuertoTaxi.Api.Services;

namespace PuertoTaxi.Api.Tests;

/// <summary>
/// Levanta la API real (pipeline completo) contra una base SQL Server LocalDB distinta por clase de prueba.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    public string DatabaseName { get; } = "PuertoTaxiTests_" + Guid.NewGuid().ToString("N");

    // En Linux no existe LocalDB. PUERTOTAXI_TEST_DB_TEMPLATE permite usar otro
    // SQL (p. ej. el contenedor Docker) con {db} como marcador de la base.
    public string ConnectionString
    {
        get
        {
            var template = Environment.GetEnvironmentVariable("PUERTOTAXI_TEST_DB_TEMPLATE");
            return string.IsNullOrWhiteSpace(template)
                ? $"Server=(localdb)\\MSSQLLocalDB;Database={DatabaseName};Trusted_Connection=True;" +
                  "TrustServerCertificate=True;MultipleActiveResultSets=True"
                : template.Replace("{db}", DatabaseName, StringComparison.Ordinal);
        }
    }

    // Límites altos por defecto: las pruebas no deben chocar con el rate limiting.
    public int AuthPermitLimit { get; }
    public int OtpPermitLimit { get; }
    public int GlobalPermitLimit { get; }
    public int RefreshPermitLimit { get; } = 10_000;

    public const string AdminEmail = "admin@test.local";
    public const string AdminPassword = "Admin.12345";
    public const string DriverPassword = "Chofer.12345";

    private readonly IWhatsAppSender? _whatsappOverride;

    public ApiFactory() : this(10_000, 10_000, 100_000, whatsappOverride: null)
    {
    }

    internal ApiFactory(int authPermitLimit, int otpPermitLimit, int globalPermitLimit)
        : this(authPermitLimit, otpPermitLimit, globalPermitLimit, whatsappOverride: null)
    {
    }

    /// <summary>Factory con un IWhatsAppSender falso para probar envíos exitosos/fallidos.</summary>
    internal ApiFactory(IWhatsAppSender whatsappOverride)
        : this(10_000, 10_000, 100_000, whatsappOverride)
    {
    }

    private ApiFactory(
        int authPermitLimit,
        int otpPermitLimit,
        int globalPermitLimit,
        IWhatsAppSender? whatsappOverride)
    {
        _whatsappOverride = whatsappOverride;
        AuthPermitLimit = authPermitLimit;
        OtpPermitLimit = otpPermitLimit;
        GlobalPermitLimit = globalPermitLimit;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        builder.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = ConnectionString,
            ["Seed:AdminEmail"] = AdminEmail,
            ["Seed:AdminPhone"] = "50600000001",
            ["Seed:AdminPassword"] = AdminPassword,
            ["Seed:DemoData"] = "false",
            ["App:AllowedOrigins"] = "",
            ["App:AuthRateLimitPerMinute"] = AuthPermitLimit.ToString(),
            ["App:OtpRateLimitPerMinute"] = OtpPermitLimit.ToString(),
            ["App:GlobalRateLimitPerMinute"] = GlobalPermitLimit.ToString(),
            ["App:RefreshRateLimitPerMinute"] = RefreshPermitLimit.ToString(),
            ["App:PendingTripSeconds"] = "300"
        }));

        builder.ConfigureServices(services =>
        {
            var toRemove = services
                .Where(d => d.ServiceType == typeof(DbContextOptions<AppDbContext>)
                         || d.ServiceType == typeof(DbContextOptions)
                         || d.ServiceType == typeof(AppDbContext))
                .ToList();

            foreach (var descriptor in toRemove)
                services.Remove(descriptor);

            // El servicio de mantenimiento no debe correr en pruebas: interfiere
            // con las migraciones y con viajes/OTP creados por cada test.
            var maintenance = services
                .Where(d => d.ServiceType == typeof(IHostedService)
                         && d.ImplementationType == typeof(MaintenanceService))
                .ToList();
            foreach (var descriptor in maintenance)
                services.Remove(descriptor);

            services.AddDbContext<AppDbContext>(o => o.UseSqlServer(ConnectionString));

            if (_whatsappOverride is not null)
            {
                var whatsappDescriptors = services
                    .Where(d => d.ServiceType == typeof(IWhatsAppSender))
                    .ToList();
                foreach (var descriptor in whatsappDescriptors)
                    services.Remove(descriptor);

                services.AddSingleton(_whatsappOverride);
            }
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        var host = base.CreateHost(builder);

        try
        {
            using var scope = host.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            // SQL Server puede tardar en quedar listo justo después de crearse.
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    db.Database.Migrate();
                    break;
                }
                catch (SqlException) when (attempt < 6)
                {
                    Thread.Sleep(750);
                }
            }

            DbSeeder.SeedAsync(scope.ServiceProvider).GetAwaiter().GetResult();

            return host;
        }
        catch
        {
            host.Dispose();
            throw;
        }
    }

    public CapturingSmsSender Sms => Services.GetRequiredService<CapturingSmsSender>();

    public async Task<T> WithDbAsync<T>(Func<AppDbContext, Task<T>> action)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await action(db);
    }

    public async Task WithDbAsync(Func<AppDbContext, Task> action)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await action(db);
    }

    public override async ValueTask DisposeAsync()
    {
        // Primero se detiene y libera el host de pruebas (servicios y conexiones).
        await base.DisposeAsync();

        // Luego se limpian los pools de SQL para que ninguna conexión idle impida
        // borrar la base PuertoTaxiTests_<guid>.
        SqlConnection.ClearAllPools();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(ConnectionString)
            .Options;
        await using var db = new AppDbContext(options);
        await db.Database.EnsureDeletedAsync();

        SqlConnection.ClearAllPools();
    }
}
