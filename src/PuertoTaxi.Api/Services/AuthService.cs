using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PuertoTaxi.Api.Contracts;
using PuertoTaxi.Api.Data;
using PuertoTaxi.Api.Domain;

namespace PuertoTaxi.Api.Services;

public sealed class AuthService(
    AppDbContext db,
    IPasswordHasher<User> hasher,
    TokenService tokens,
    ILogger<AuthService> logger)
{
    private const int MaxFailedAttempts = 5;
    private static readonly TimeSpan LockoutWindow = TimeSpan.FromMinutes(15);

    // Hash dummy para que un correo inexistente cueste el mismo PBKDF2 que uno real
    // y no se pueda enumerar cuentas midiendo tiempos de respuesta.
    private static readonly User DummyUser = new()
    {
        Id = Guid.Empty,
        Email = "dummy@invalid.local"
    };
    private static readonly string DummyPasswordHash =
        new PasswordHasher<User>().HashPassword(DummyUser, "PuertoTaxi-Dummy-Password-2026!");

    public async Task<(AuthResponse? Response, string? Error)> LoginAsync(
        LoginRequest request, string? ip, CancellationToken ct)
    {
        var email = request.Email.Trim().ToLowerInvariant();

        var user = await db.Users
            .Include(u => u.DriverProfile)
            .SingleOrDefaultAsync(u => u.Email == email, ct);

        // Respuesta genérica y mismo costo para no revelar si el correo existe.
        // Un chofer no aprobado tampoco obtiene token (se trata como credencial inválida).
        var driverNotApproved = user?.Role == UserRole.Driver
            && user.DriverProfile is not { IsApproved: true };

        if (user is null || string.IsNullOrEmpty(user.PasswordHash) || !user.IsActive || driverNotApproved)
        {
            hasher.VerifyHashedPassword(DummyUser, DummyPasswordHash, request.Password);
            return (null, "invalid_credentials");
        }

        var now = DateTime.UtcNow;
        var locked = user.LockoutEndUtc is not null && user.LockoutEndUtc > now;

        // Se verifica siempre contra el hash real (incluso bloqueado) para no
        // filtrar por tiempo ni por estado de la cuenta.
        var result = hasher.VerifyHashedPassword(user, user.PasswordHash, request.Password);

        if (locked)
        {
            // Mismo error genérico que credenciales incorrectas; no se extiende el bloqueo.
            return (null, "invalid_credentials");
        }

        if (result == PasswordVerificationResult.Failed)
        {
            user.FailedLoginCount++;
            if (user.FailedLoginCount >= MaxFailedAttempts)
            {
                user.LockoutEndUtc = now.Add(LockoutWindow);
                user.FailedLoginCount = 0;
                logger.LogWarning("Cuenta bloqueada por intentos fallidos: {UserId}", user.Id);
            }

            await db.SaveChangesAsync(ct);
            return (null, "invalid_credentials");
        }

        if (result == PasswordVerificationResult.SuccessRehashNeeded)
            user.PasswordHash = hasher.HashPassword(user, request.Password);

        user.FailedLoginCount = 0;
        user.LockoutEndUtc = null;

        var response = await tokens.IssueAsync(user, ip, ct);
        return (response, null);
    }
}
