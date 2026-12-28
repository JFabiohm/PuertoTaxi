using System.Net;
using System.Net.Sockets;

namespace PuertoTaxi.Api.Security;

/// <summary>
/// Calcula una clave estable de cliente para rate limiting a partir de la IP
/// remota (ya resuelta por ForwardedHeaders cuando Proxy:Enabled está activo).
/// IPv4 se conserva completa; IPv6 se agrupa por prefijo /64 porque cada
/// dispositivo del hogar suele controlar todo un /64 y podría rotar la
/// dirección para esquivar los límites.
/// </summary>
public static class ClientIdentity
{
    public static string Key(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;
        if (address is null) return "unknown";

        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var bytes = address.GetAddressBytes();
            // Conservar solo los primeros 8 bytes (64 bits) y el resto en cero.
            for (var i = 8; i < bytes.Length; i++)
                bytes[i] = 0;

            return new IPAddress(bytes).ToString() + "/64";
        }

        return address.ToString();
    }
}
