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

        var knownProxies = (proxyOptions.KnownProxies ?? [])
            .Select(value => value?.Trim())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToArray();
        var knownNetworks = (proxyOptions.KnownNetworks ?? [])
            .Select(value => value?.Trim())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToArray();

        if (knownProxies.Length == 0 && knownNetworks.Length == 0)
            throw new InvalidOperationException(
                "Proxy:KnownProxies o Proxy:KnownNetworks es obligatoria cuando Proxy:Enabled está activo.");

        var parsedProxies = new List<System.Net.IPAddress>();
        foreach (var value in knownProxies)
        {
            // No se aceptan nombres de host: solo IPs literales para evitar
            // resolver DNS durante el arranque y confiar en un rango inesperado.
            if (!System.Net.IPAddress.TryParse(value, out var address))
                throw new InvalidOperationException($"Proxy:KnownProxies contiene una IP inválida: {value}");

            parsedProxies.Add(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);
        }

        var parsedNetworks = new List<System.Net.IPNetwork>();
        foreach (var value in knownNetworks)
        {
            if (!System.Net.IPNetwork.TryParse(value, out var network))
                throw new InvalidOperationException($"Proxy:KnownNetworks contiene una red CIDR inválida: {value}");

            parsedNetworks.Add(network);
        }

        services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            o.ForwardLimit = proxyOptions.ForwardLimit;
            o.KnownIPNetworks.Clear();
            o.KnownProxies.Clear();

            foreach (var address in parsedProxies)
                o.KnownProxies.Add(address);
            foreach (var network in parsedNetworks)
                o.KnownIPNetworks.Add(network);
        });
    }
}
