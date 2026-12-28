using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;

namespace PuertoTaxi.Api.Security;

/// <summary>
/// Configura ForwardedHeadersOptions a partir de ProxyOptions solo cuando el
/// proxy está explícitamente habilitado. Valida IPs literales y límites para
/// evitar confiar en cabeceras X-Forwarded-* de clientes arbitrarios.
/// </summary>
public static class ForwardedHeadersSetup
{
    public static void Configure(IServiceCollection services, Configuration.ProxyOptions proxyOptions)
    {
        if (!proxyOptions.Enabled)
            return;

        if (proxyOptions.ForwardLimit is < 1 or > 5)
            throw new InvalidOperationException("Proxy:ForwardLimit debe estar entre 1 y 5.");

        var knownProxies = proxyOptions.KnownProxies
            .Select(value => value?.Trim())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToArray();

        if (knownProxies.Length == 0)
            throw new InvalidOperationException("Proxy:KnownProxies es obligatoria cuando Proxy:Enabled está activo.");

        var parsedProxies = new List<System.Net.IPAddress>();
        foreach (var value in knownProxies)
        {
            // No se aceptan nombres de host: solo IPs literales para evitar
            // resolver DNS durante el arranque y confiar en un rango inesperado.
            if (!System.Net.IPAddress.TryParse(value, out var address))
                throw new InvalidOperationException($"Proxy:KnownProxies contiene una IP inválida: {value}");

            parsedProxies.Add(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);
        }

        services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            o.ForwardLimit = proxyOptions.ForwardLimit;
            o.KnownIPNetworks.Clear();
            o.KnownProxies.Clear();

            foreach (var address in parsedProxies)
                o.KnownProxies.Add(address);
        });
    }
}
