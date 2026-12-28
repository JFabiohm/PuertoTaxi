namespace PuertoTaxi.Api.Domain;

/// <summary>
/// Catálogo canónico de tipos de unidad. El valor almacenado es este catálogo
/// en mayúsculas y sin tilde; las etiquetas visibles viven en el frontend.
/// </summary>
public static class UnitTypes
{
    public const string Any = "CUALQUIERA";
    public const string Sedan = "SEDAN";

    /// <summary>Alias histórico aceptado solo a la entrada y normalizado a SEDAN.</summary>
    public const string SedanAlias = "SEDÁN";

    public const string InvalidMessage =
        "Tipo de unidad no válido. Valores permitidos: CUALQUIERA, SEDAN, RURAL, DISCAPACIDAD, VAN.";

    public static readonly string[] All =
    [
        Any,
        Sedan,
        "RURAL",
        "DISCAPACIDAD",
        "VAN"
    ];

    /// <summary>Devuelve el valor canónico o null si no pertenece al catálogo.</summary>
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        var upper = value.Trim().ToUpperInvariant();
        if (upper == SedanAlias) upper = Sedan;

        return All.Contains(upper, StringComparer.Ordinal) ? upper : null;
    }

    public static bool IsValid(string? value) => Normalize(value) is not null;

    /// <summary>Para campos opcionales: vacío se interpreta como CUALQUIERA.</summary>
    public static bool IsValidOrEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) || IsValid(value);

    /// <summary>
    /// Canoniza un valor guardado (incluidos datos legados) para comparaciones.
    /// Si es desconocido conserva el texto en mayúsculas para no alterar la respuesta.
    /// </summary>
    public static string CanonicalOrRaw(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        return Normalize(value) ?? value.Trim().ToUpperInvariant();
    }

    /// <summary>
    /// Variantes almacenadas que equivalen al tipo de unidad de un chofer.
    /// Incluye CUALQUIERA (viaje sin preferencia) y SEDÁN legado cuando aplica.
    /// </summary>
    public static string[] EquivalentStoredValues(string? driverUnit)
    {
        var canonical = CanonicalOrRaw(driverUnit, Any);
        return canonical == Sedan
            ? [Any, Sedan, SedanAlias]
            : [Any, canonical];
    }
}
