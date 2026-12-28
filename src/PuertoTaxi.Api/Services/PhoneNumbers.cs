namespace PuertoTaxi.Api.Services;

/// <summary>
/// Normalización canónica de teléfonos. Se guarda solo dígitos y los 8 dígitos
/// locales de Costa Rica se convierten a 506XXXXXXXX; el resto (E.164 de 9 a 15
/// dígitos) se conserva tal cual.
/// </summary>
public static class PhoneNumbers
{
    /// <summary>Solo los dígitos del valor recibido.</summary>
    public static string Digits(string? phone) =>
        new((phone ?? string.Empty).Where(char.IsDigit).ToArray());

    /// <summary>Forma canónica usada en BD y en el hash del OTP.</summary>
    public static string Normalize(string? phone)
    {
        var digits = Digits(phone);
        if (digits.Length == 0) return string.Empty;

        // Formato local costarricense: 8888-8888 / 88888888 -> 50688888888.
        if (digits.Length == 8) return "506" + digits;

        // Ya viene con código de país de Costa Rica.
        if (digits.Length == 11 && digits.StartsWith("506", StringComparison.Ordinal))
            return digits;

        // Otros largos (9 a 15): número extranjero en formato internacional.
        return digits;
    }

    /// <summary>
    /// Variante legada de 8 dígitos (sin el código 506) de un teléfono
    /// costarricense canónico; null si el número no es de Costa Rica.
    /// Se usa para reconciliar cuentas guardadas antes de la normalización.
    /// </summary>
    public static string? LegacyLocalVariant(string? phone)
    {
        var normalized = Normalize(phone);
        return normalized.Length == 11 && normalized.StartsWith("506", StringComparison.Ordinal)
            ? normalized[3..]
            : null;
    }

    /// <summary>Formato E.164 con '+' para proveedores como WhatsApp Cloud API.</summary>
    public static string ToE164(string? phone)
    {
        var normalized = Normalize(phone);
        return normalized.Length == 0 ? string.Empty : "+" + normalized;
    }
}
