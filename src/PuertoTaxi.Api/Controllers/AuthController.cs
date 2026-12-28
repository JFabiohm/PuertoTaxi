using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Options;
using PuertoTaxi.Api.Configuration;
using PuertoTaxi.Api.Contracts;
using PuertoTaxi.Api.Security;
using PuertoTaxi.Api.Services;

namespace PuertoTaxi.Api.Controllers;

[ApiController]
[Route("api/auth")]
[Produces("application/json")]
public sealed class AuthController(
    AuthService auth,
    OtpService otp,
    TokenService tokens,
    AuditService audit,
    CurrentUser current,
    IConfiguration config,
    IHostEnvironment env,
    AccountRateLimiter accountLimiter,
    IOptions<AppOptions> appOptions,
    ILogger<AuthController> logger) : ControllerBase
{
    private readonly AppOptions _app = appOptions.Value;

    private bool SecureCookies => !env.IsDevelopment() && !env.IsEnvironment("Testing");

    /// <summary>
    /// Límite por cuenta normalizada (email/teléfono). Se evalúa luego del model
    /// binding; el GlobalLimiter sigue aplicando por IP como respaldo.
    /// </summary>
    private IActionResult? LimitByAccount(string kind, string account, int permitLimit)
    {
        if (accountLimiter.TryAcquire($"{kind}:{account}", permitLimit))
            return null;

        Response.Headers.RetryAfter = "60";
        return Problem(statusCode: StatusCodes.Status429TooManyRequests,
            title: "Demasiadas solicitudes",
            detail: "Demasiadas solicitudes. Espera un minuto antes de intentar de nuevo.");
    }

    // Respuesta sin tokens: la sesión vive en las cookies HttpOnly.
    private static object WithoutTokens(AuthResponse response) =>
        new { response.User, response.AccessTokenExpiresAtUtc, response.RefreshTokenExpiresAtUtc };

    // El cliente web pide una respuesta sin tokens: la sesión vive en cookies
    // HttpOnly. Los clientes existentes siguen recibiendo el AuthResponse completo.
    private object ToClient(AuthResponse response) =>
        Request.Headers.ContainsKey(AuthCookies.CookieAuthHeader)
            ? WithoutTokens(response)
            : response;

    /// <summary>Login de choferes y administradores (email + contraseña).</summary>
    [HttpPost("login")]
    [AllowAnonymous]
    public async Task<IActionResult> Login(LoginRequest request, CancellationToken ct)
    {
        var limited = LimitByAccount("auth:login", request.Email.Trim().ToLowerInvariant(),
            _app.AuthRateLimitPerMinute);
        if (limited is not null) return limited;

        var (response, error) = await auth.LoginAsync(request, current.Ip, ct);

        if (error is not null)
        {
            // Mismo estado y mensaje para correo inexistente, contraseña incorrecta
            // o cuenta bloqueada: evita enumeración de cuentas y ataques de estado.
            logger.LogWarning("Intento de inicio de sesión fallido para {Email}", request.Email);
            return Problem(statusCode: 401, title: "Credenciales inválidas",
                detail: "Correo o contraseña incorrectos.");
        }

        await audit.LogAsync("auth.login", "User", response!.User.Id.ToString(), ct: ct);
        AuthCookies.Set(Response, response!, SecureCookies);
        return Ok(ToClient(response!));
    }

    /// <summary>Envía un OTP al teléfono (pasajeros).</summary>
    [HttpPost("otp/request")]
    [AllowAnonymous]
    public async Task<IActionResult> RequestOtp(OtpRequestDto request, CancellationToken ct)
    {
        var limited = LimitByAccount("otp:request", PhoneNumbers.Normalize(request.Phone),
            Math.Max(1, _app.OtpRateLimitPerMinute / 2));
        if (limited is not null) return limited;

        var (error, code) = await otp.RequestAsync(request.Phone, ct);

        if (error == "cooldown")
            return Problem(statusCode: 429, title: "Espera un momento",
                detail: "Ya se envió un código recientemente. Espera un minuto.");

        if (error == "daily_limit")
            return Problem(statusCode: 429, title: "Límite diario alcanzado",
                detail: "Se alcanzó el máximo de códigos por día para este número.");

        if (error == "busy")
            return Problem(statusCode: 503, title: "Sistema ocupado",
                detail: "Hay otra solicitud en curso para este número. Intenta de nuevo en unos segundos.");

        if (error == "sms_failed")
            return Problem(statusCode: 502, title: "No se pudo enviar el código",
                detail: "Intenta de nuevo en unos minutos.");

        // Solo en Development/Testing y con la bandera explícita se devuelve el
        // código; en producción nunca se expone (el arranque rechaza esas banderas).
        var isDevOrTest = env.IsDevelopment() || env.IsEnvironment("Testing");
        var exposeCode = isDevOrTest &&
            (config.GetValue<bool>("Otp:TestMode") ||
             config.GetValue<bool>("Otp:ExposeCodeInDevelopment"));
        if (exposeCode)
            return Accepted(new { ok = true, devCode = code });

        // Respuesta uniforme: no revela si el número ya existe.
        return Accepted(new { ok = true });
    }

    /// <summary>Valida el OTP y devuelve tokens de pasajero.</summary>
    [HttpPost("otp/verify")]
    [AllowAnonymous]
    public async Task<IActionResult> VerifyOtp(OtpVerifyRequest request, CancellationToken ct)
    {
        var limited = LimitByAccount("otp:verify", PhoneNumbers.Normalize(request.Phone),
            Math.Max(1, _app.OtpRateLimitPerMinute * 3));
        if (limited is not null) return limited;

        var (user, error) = await otp.VerifyAsync(request.Phone, request.Code, ct);

        if (error is not null)
        {
            var (status, title) = error switch
            {
                "too_many_attempts" => (423, "Demasiados intentos"),
                "expired" => (400, "Código expirado"),
                "no_active_code" => (400, "No hay código activo"),
                _ => (400, "Código incorrecto")
            };
            return Problem(statusCode: status, title: title, detail: "Verifica el código e intenta de nuevo.");
        }

        var response = await tokens.IssueAsync(user!, current.Ip, ct);
        await audit.LogAsync("auth.otp_verify", "User", user!.Id.ToString(), ct: ct);
        AuthCookies.Set(Response, response, SecureCookies);
        return Ok(ToClient(response));
    }

    /// <summary>Rota el refresh token y entrega un nuevo access token.</summary>
    [HttpPost("refresh")]
    [AllowAnonymous]
    [EnableRateLimiting("refresh")]
    public async Task<IActionResult> Refresh([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RefreshRequest? request, CancellationToken ct)
    {
        // El navegador no conoce el refresh token: lo toma de la cookie HttpOnly.
        var raw = request?.RefreshToken;
        var fromCookie = false;
        if (string.IsNullOrWhiteSpace(raw))
            fromCookie = Request.Cookies.TryGetValue(AuthCookies.Refresh, out raw);

        var (response, error) = await tokens.RotateAsync(raw ?? string.Empty, current.Ip, ct);

        if (error is not null)
        {
            // Concurrencia legítima o rotación recién hecha: el ganador ya emitió
            // las cookies nuevas. NO se borran cookies aquí (el perdedor suele
            // responder después y mataría la sesión del navegador).
            if (error == "refresh_token_rotated_recently")
            {
                logger.LogInformation("Refresh concurrente o ya rotado recientemente");

                if (fromCookie)
                    return NoContent();

                // Cliente legacy con refreshToken explícito: no recibe tokens nuevos.
                return Problem(statusCode: 409, title: "Rotación en curso",
                    detail: "Reintenta con el token más reciente.");
            }

            logger.LogWarning("Refresh rechazado: {Error}", error);
            AuthCookies.Clear(Response, SecureCookies);
            return Problem(statusCode: 401, title: "Sesión inválida",
                detail: "Inicia sesión de nuevo.");
        }

        AuthCookies.Set(Response, response!, SecureCookies);

        // Si el refresh vino de la cookie, la respuesta SIEMPRE va sin tokens en el
        // body (aunque el cliente no mande X-Cookie-Auth). Solo los clientes legacy
        // que mandan refreshToken explícito reciben el AuthResponse completo.
        return Ok(fromCookie ? WithoutTokens(response!) : ToClient(response!));
    }

    /// <summary>Revoca el refresh token actual.</summary>
    [HttpPost("logout")]
    [AllowAnonymous]
    [EnableRateLimiting("refresh")]
    public async Task<IActionResult> Logout([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RefreshRequest? request, CancellationToken ct)
    {
        var raw = request?.RefreshToken;
        if (string.IsNullOrWhiteSpace(raw))
            Request.Cookies.TryGetValue(AuthCookies.Refresh, out raw);

        await tokens.RevokeAsync(raw ?? string.Empty, ct);
        AuthCookies.Clear(Response, SecureCookies);
        return NoContent();
    }
}
