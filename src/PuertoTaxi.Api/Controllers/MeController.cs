using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PuertoTaxi.Api.Contracts;
using PuertoTaxi.Api.Data;
using PuertoTaxi.Api.Domain;
using PuertoTaxi.Api.Mapping;
using PuertoTaxi.Api.Security;
using PuertoTaxi.Api.Services;

namespace PuertoTaxi.Api.Controllers;

[ApiController]
[Route("api/me")]
[Authorize]
[Produces("application/json")]
public sealed class MeController(
    AppDbContext db,
    CurrentUser current,
    IPasswordHasher<User> hasher,
    TokenService tokens,
    AuditService audit) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<UserDto>> Get(CancellationToken ct)
    {
        var id = current.RequireId();
        var user = await db.Users
            .Include(u => u.DriverProfile)
            .SingleOrDefaultAsync(u => u.Id == id, ct);

        if (user is null || !user.IsActive) return NotFound();
        return Ok(user.ToUserDto());
    }

    /// <summary>Solo permite cambiar el nombre. Rol, teléfono, email y estado NO se tocan desde aquí.</summary>
    [HttpPatch]
    public async Task<ActionResult<UserDto>> Update(UpdateMeRequest request, CancellationToken ct)
    {
        var id = current.RequireId();
        var user = await db.Users
            .Include(u => u.DriverProfile)
            .SingleOrDefaultAsync(u => u.Id == id, ct);

        if (user is null || !user.IsActive) return NotFound();

        if (request.FullName is not null)
            user.FullName = request.FullName.Trim();

        user.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        return Ok(user.ToUserDto());
    }

    /// <summary>
    /// Cambio de contraseña propio para cuentas con contraseña (choferes y admins).
    /// Los pasajeros usan OTP y no pueden adquirir contraseña por esta vía.
    /// </summary>
    [HttpPost("password")]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request, CancellationToken ct)
    {
        var id = current.RequireId();
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == id, ct);

        if (user is null || !user.IsActive) return NotFound();

        // Solo Driver/Admin con contraseña: nunca convertir a un pasajero en cuenta con contraseña.
        if (user.Role == UserRole.Passenger || string.IsNullOrEmpty(user.PasswordHash))
        {
            return Problem(statusCode: StatusCodes.Status409Conflict,
                title: "Cuenta sin contraseña",
                detail: "Esta cuenta no usa contraseña. Los pasajeros inician sesión con código OTP.");
        }

        var verification = hasher.VerifyHashedPassword(user, user.PasswordHash, request.CurrentPassword);
        if (verification == PasswordVerificationResult.Failed)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest,
                title: "Contraseña actual incorrecta",
                detail: "Verifica tu contraseña actual e intenta de nuevo.");
        }

        user.PasswordHash = hasher.HashPassword(user, request.NewPassword);
        user.UpdatedAtUtc = DateTime.UtcNow;
        user.FailedLoginCount = 0;
        user.LockoutEndUtc = null;
        await db.SaveChangesAsync(ct);

        // Cerrar todas las sesiones renovables del usuario tras cambiar la contraseña.
        await tokens.RevokeAllForUserAsync(user.Id, ct);
        await audit.LogAsync("auth.password_change", "User", user.Id.ToString(), ct: ct);

        return NoContent();
    }
}
