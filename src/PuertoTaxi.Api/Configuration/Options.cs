namespace PuertoTaxi.Api.Configuration;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    public string Key { get; set; } = string.Empty;
    public string Issuer { get; set; } = "puertotaxi-api";
    public string Audience { get; set; } = "puertotaxi-app";
    public int AccessTokenMinutes { get; set; } = 60;
    public int RefreshTokenDays { get; set; } = 30;

    /// <summary>
    /// Ventana de gracia (en segundos) tras rotar un refresh token en la que
    /// volver a presentar el token anterior se trata como concurrencia legítima
    /// y NO se revoca la cadena de la sesión. Pasado ese tiempo se considera
    /// reuso real (posible robo) y se revoca la cadena completa.
    /// Compromiso: una ventana más larga reduce falsos positivos por pestañas
    /// concurrentes, pero amplía el tiempo en que un token robado sigue siendo
    /// aceptado sin revocar la sesión; por eso se limita a 60 segundos.
    /// </summary>
    public int RefreshReuseGraceSeconds { get; set; } = 10;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Key) || Key.Length < 32)
            throw new InvalidOperationException(
                "Jwt:Key no está configurada o es demasiado corta (mínimo 32 caracteres). " +
                "Configúrala con 'dotnet user-secrets' o una variable de entorno.");
        if (AccessTokenMinutes is < 5 or > 1440)
            throw new InvalidOperationException("Jwt:AccessTokenMinutes debe estar entre 5 y 1440.");
        if (RefreshReuseGraceSeconds is < 0 or > 60)
            throw new InvalidOperationException(
                "Jwt:RefreshReuseGraceSeconds debe estar entre 0 y 60 segundos " +
                "(ventana de gracia para reintentos concurrentes de refresh).");
    }
}

public sealed class OtpOptions
{
    public const string SectionName = "Otp";

    public int TtlMinutes { get; set; } = 5;
    public int MaxAttempts { get; set; } = 5;
    public int CooldownSeconds { get; set; } = 60;
    public int MaxPerDay { get; set; } = 10;

    /// <summary>
    /// Espera máxima (milisegundos) para obtener el bloqueo de teléfono en SQL
    /// Server (sp_getapplock). Si expira, la solicitud devuelve error "busy".
    /// </summary>
    public int RequestLockTimeoutMilliseconds { get; set; } = 5000;

    /// <summary>
    /// Modo temporal para probar sin proveedor de SMS: no envía nada y devuelve
    /// el código en la respuesta. El arranque lo rechaza fuera de Development/Testing.
    /// </summary>
    public bool TestMode { get; set; }

    /// <summary>Expone el código OTP en la respuesta (solo permitido en Development/Testing).</summary>
    public bool ExposeCodeInDevelopment { get; set; }
}

public sealed class SeedOptions
{
    public const string SectionName = "Seed";

    public string AdminEmail { get; set; } = "admin@puertotaxi.local";
    public string AdminPhone { get; set; } = "50600000000";
    public string AdminPassword { get; set; } = string.Empty;
    public bool DemoData { get; set; }
}

public sealed class AppOptions
{
    public const string SectionName = "App";

    /// <summary>Segundos que un viaje queda en la bolsa de pendientes antes de expirar.</summary>
    public int PendingTripSeconds { get; set; } = 600;

    /// <summary>Orígenes permitidos para CORS (separados por coma).</summary>
    public string AllowedOrigins { get; set; } = "";

    /// <summary>Máximo de peticiones por minuto y por IP en endpoints generales.</summary>
    public int GlobalRateLimitPerMinute { get; set; } = 120;

    /// <summary>Horas que se conservan los mensajes de chat antes de purgarse.</summary>
    public int ChatRetentionHours { get; set; } = 24;

    public int AuthRateLimitPerMinute { get; set; } = 5;
    public int RefreshRateLimitPerMinute { get; set; } = 60;
    public int OtpRateLimitPerMinute { get; set; } = 4;
    public int ChatRateLimitPerMinute { get; set; } = 40;
}

public sealed class ProxyOptions
{
    public const string SectionName = "Proxy";

    /// <summary>
    /// Si es true, la API confía en X-Forwarded-For/X-Forwarded-Proto solo
    /// cuando la conexión viene de una IP listada en KnownProxies. Por defecto
    /// false: no se confía en cabeceras de proxy enviadas por el cliente.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>IPs (IPv4 o IPv6) de los proxies confiables, una por elemento.</summary>
    public string[] KnownProxies { get; set; } = [];

    /// <summary>Redes CIDR (p. ej. 10.0.0.0/8 o 2001:db8::/32) de proxies confiables.</summary>
    public string[] KnownNetworks { get; set; } = [];

    /// <summary>
    /// Número máximo de saltos de proxy que se procesan en las cabeceras
    /// reenviadas. Un valor bajo (p. ej. 1) evita que un cliente falsifique
    /// la IP añadiendo cabeceras extra.
    /// </summary>
    public int ForwardLimit { get; set; } = 1;
}

public sealed class WhatsAppOptions
{
    public const string SectionName = "WhatsApp";

    public string PhoneNumberId { get; set; } = string.Empty;
    public string AccessToken { get; set; } = string.Empty;
    public string CentralPhoneNumber { get; set; } = string.Empty;
    public string GraphApiVersion { get; set; } = "v23.0";
    public string OtpTemplateName { get; set; } = "puertotaxi_otp";
    public string OtpTemplateLanguage { get; set; } = "es";
    public string EmergencyTemplateName { get; set; } = "puertotaxi_emergencia";
    public string EmergencyTemplateLanguage { get; set; } = "es";

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(PhoneNumberId) &&
        !string.IsNullOrWhiteSpace(AccessToken) &&
        !string.IsNullOrWhiteSpace(CentralPhoneNumber);

    public bool IsOtpConfigured =>
        !string.IsNullOrWhiteSpace(PhoneNumberId) &&
        !string.IsNullOrWhiteSpace(AccessToken);
}
