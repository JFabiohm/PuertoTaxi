using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using PuertoTaxi.Api.Configuration;
using PuertoTaxi.Api.Contracts;
using PuertoTaxi.Api.Data;
using PuertoTaxi.Api.Domain;
using PuertoTaxi.Api.Mapping;
using PuertoTaxi.Api.Security;

namespace PuertoTaxi.Api.Services;

public sealed class TokenService(
    AppDbContext db,
    IOptions<JwtOptions> options,
    ILogger<TokenService> logger)
{
    private readonly JwtOptions _jwt = options.Value;

    public string HashRefreshToken(string raw) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));

    private string CreateAccessToken(User user, out DateTime expiresAtUtc)
    {
        expiresAtUtc = DateTime.UtcNow.AddMinutes(_jwt.AccessTokenMinutes);

        var claims = new List<Claim>
        {
            new(AppClaims.UserId, user.Id.ToString()),
            new(AppClaims.Role, user.Role.ToString()),
            new(AppClaims.Phone, user.Phone),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N"))
        };

        if (!string.IsNullOrWhiteSpace(user.FullName))
            claims.Add(new Claim(AppClaims.Name, user.FullName));

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_jwt.Key));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: _jwt.Issuer,
            audience: _jwt.Audience,
            claims: claims,
            notBefore: DateTime.UtcNow,
            expires: expiresAtUtc,
            signingCredentials: creds);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static string CreateRefreshTokenRaw() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));

    public async Task<AuthResponse> IssueAsync(User user, string? ip, CancellationToken ct)
    {
        var access = CreateAccessToken(user, out var accessExpires);
        var refreshRaw = CreateRefreshTokenRaw();
        var refreshExpires = DateTime.UtcNow.AddDays(_jwt.RefreshTokenDays);

        db.RefreshTokens.Add(new RefreshToken
        {
            UserId = user.Id,
            TokenHash = HashRefreshToken(refreshRaw),
            ExpiresAtUtc = refreshExpires,
            CreatedByIp = ip?[..Math.Min(ip.Length, 64)]
        });

        user.LastLoginAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        return new AuthResponse(access, accessExpires, refreshRaw, refreshExpires, user.ToUserDto());
    }

    /// <summary>
    /// Rotación atómica con detección de reuso: si el token ya fue usado, se revoca
    /// la cadena de esa sesión (token reutilizado y sus descendientes) sin tocar
    /// las demás sesiones/dispositivos del usuario. Dentro de la ventana de gracia
    /// un segundo uso se considera concurrencia legítima y no revoca la cadena;
    /// en ese caso (o si se pierde una carrera de rotación) se devuelve el error
    /// "refresh_token_rotated_recently" para que el cliente no borre sus cookies.
    /// </summary>
    public async Task<(AuthResponse? Response, string? Error)> RotateAsync(string rawToken, string? ip, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(rawToken) || rawToken.Length > 200)
            return (null, "invalid_refresh_token");

        var hash = HashRefreshToken(rawToken);
        var now = DateTime.UtcNow;

        // Lectura sin tracking: la rotación se hace con un UPDATE condicional.
        var stored = await db.RefreshTokens.AsNoTracking()
            .Include(t => t.User).ThenInclude(u => u.DriverProfile)
            .SingleOrDefaultAsync(t => t.TokenHash == hash, ct);

        if (stored is null)
            return (null, "invalid_refresh_token");

        if (stored.RevokedAtUtc is not null)
            return await HandleAlreadyRevokedAsync(stored, hash, now, ct);

        if (stored.ExpiresAtUtc <= now)
            return (null, "refresh_token_expired");

        if (!stored.User.IsActive)
            return (null, "user_disabled");

        if (stored.User.Role == UserRole.Driver && stored.User.DriverProfile is not { IsApproved: true })
            return (null, "driver_not_approved");

        var newRaw = CreateRefreshTokenRaw();
        var newHash = HashRefreshToken(newRaw);
        var refreshExpires = now.AddDays(_jwt.RefreshTokenDays);

        // La revocación del token original y la inserción del sustituto deben ser
        // atómicas. La strategy es necesaria porque en producción SQL Server está
        // configurado con EnableRetryOnFailure y exige ejecutar transacciones a
        // través de ella.
        var strategy = db.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            // Rotación atómica: solo la primera petición logra revocar el token vigente.
            var affected = await db.RefreshTokens
                .Where(t => t.Id == stored.Id && t.RevokedAtUtc == null && t.ExpiresAtUtc > now)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(t => t.RevokedAtUtc, now)
                    .SetProperty(t => t.ReplacedByTokenHash, newHash), ct);

            if (affected == 0)
            {
                // Otra petición rotó este mismo token en paralelo. No revocamos la
                // cadena para no matar la sesión del ganador; el perdedor recibe un
                // error distinto de "reused" para que no se confunda con reuso real.
                await tx.RollbackAsync(ct);
                return ((AuthResponse?)null, (string?)"refresh_token_rotated_recently");
            }

            var newToken = new RefreshToken
            {
                UserId = stored.UserId,
                TokenHash = newHash,
                ExpiresAtUtc = refreshExpires,
                CreatedByIp = ip?[..Math.Min(ip.Length, 64)]
            };
            db.RefreshTokens.Add(newToken);

            try
            {
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            catch
            {
                // Si falla el guardado, el rollback revierte también la revocación.
                // Se quita del tracker para que un reintento de la strategy no
                // duplique la entidad añadida.
                db.Entry(newToken).State = EntityState.Detached;
                throw;
            }

            var access = CreateAccessToken(stored.User, out var accessExpires);

            return (new AuthResponse(
                access,
                accessExpires,
                newRaw,
                refreshExpires,
                stored.User.ToUserDto()), null);
        });
    }

    /// <summary>
    /// Decide qué hacer cuando el refresh token presentado ya está revocado.
    /// </summary>
    private async Task<(AuthResponse? Response, string? Error)> HandleAlreadyRevokedAsync(
        RefreshToken stored, string hash, DateTime now, CancellationToken ct)
    {
        // Si fue reemplazado hace muy poco (dentro de la ventana de gracia) es
        // probable que sea un reintento o una petición concurrente legítima del
        // mismo cliente: se rechaza SIN revocar la cadena del ganador.
        var grace = TimeSpan.FromSeconds(Math.Max(0, _jwt.RefreshReuseGraceSeconds));
        var withinGrace = stored.ReplacedByTokenHash is not null &&
            grace > TimeSpan.Zero &&
            stored.RevokedAtUtc is not null &&
            now - stored.RevokedAtUtc.Value <= grace;

        if (withinGrace)
        {
            logger.LogInformation(
                "Refresh ya rotado dentro de la ventana de gracia para usuario {UserId}",
                stored.UserId);
            return (null, "refresh_token_rotated_recently");
        }

        // Posible robo/reuso: matamos solo la cadena de esta sesión.
        logger.LogWarning("Reuso de refresh token detectado para usuario {UserId}", stored.UserId);
        await RevokeChainAsync(hash, ct);
        return (null, "refresh_token_reused");
    }

    /// <summary>
    /// Revoca el token indicado y todos los que salieron de él (misma sesión).
    /// Se ejecuta en una transacción con la execution strategy de EF Core y con
    /// un tope defensivo de profundidad para evitar recorridos patológicos.
    /// </summary>
    private async Task RevokeChainAsync(string tokenHash, CancellationToken ct)
    {
        const int MaxDepth = 100;
        var now = DateTime.UtcNow;
        var strategy = db.Database.CreateExecutionStrategy();

        await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var current = tokenHash;
            var visited = new HashSet<string>(StringComparer.Ordinal);

            for (var depth = 0; depth < MaxDepth; depth++)
            {
                if (string.IsNullOrEmpty(current) || !visited.Add(current))
                    break;

                var next = await db.RefreshTokens.AsNoTracking()
                    .Where(t => t.TokenHash == current)
                    .Select(t => t.ReplacedByTokenHash)
                    .SingleOrDefaultAsync(ct);

                await db.RefreshTokens
                    .Where(t => t.TokenHash == current && t.RevokedAtUtc == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAtUtc, now), ct);

                current = next;
            }

            await tx.CommitAsync(ct);
        });
    }

    public async Task RevokeAsync(string rawToken, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(rawToken)) return;
        var hash = HashRefreshToken(rawToken);
        var stored = await db.RefreshTokens.SingleOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (stored is null || stored.RevokedAtUtc is not null) return;

        stored.RevokedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public async Task RevokeAllForUserAsync(Guid userId, CancellationToken ct)
    {
        await db.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAtUtc, DateTime.UtcNow), ct);
    }
}
