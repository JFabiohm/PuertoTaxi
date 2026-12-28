using System.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using PuertoTaxi.Api.Contracts;
using PuertoTaxi.Api.Data;
using PuertoTaxi.Api.Domain;
using PuertoTaxi.Api.Mapping;
using PuertoTaxi.Api.Realtime;
using PuertoTaxi.Api.Security;
using PuertoTaxi.Api.Services;

namespace PuertoTaxi.Api.Controllers;

[ApiController]
[Route("api/admin")]
[Authorize(Policy = Policies.AdminOnly)]
[Produces("application/json")]
public sealed class AdminController(
    AppDbContext db,
    IPasswordHasher<User> hasher,
    AuditService audit,
    TokenService tokens,
    IRealtimeNotifier realtime,
    ILogger<AdminController> logger) : ControllerBase
{
    private const string DriverDeactivatedReason = "Chofer desactivado por administración";

    [HttpGet("users")]
    public async Task<ActionResult<IReadOnlyList<AdminUserDto>>> Users(CancellationToken ct)
    {
        var users = await db.Users.AsNoTracking()
            .OrderByDescending(u => u.CreatedAtUtc)
            .Select(u => new AdminUserDto(
                u.Id, u.FullName, u.Email, u.Phone, u.Role.ToString(),
                u.IsActive, u.CreatedAtUtc, u.LastLoginAtUtc))
            .ToListAsync(ct);

        return Ok(users);
    }

    [HttpGet("passengers")]
    public async Task<ActionResult<IReadOnlyList<AdminPassengerDto>>> Passengers(CancellationToken ct)
    {
        var passengers = await db.Users.AsNoTracking()
            .Where(u => u.Role == UserRole.Passenger)
            .OrderBy(u => u.Phone)
            .Select(u => new AdminPassengerDto(
                u.Phone,
                db.Trips.Count(t => t.PassengerId == u.Id),
                db.EmergencyAlerts.Any(e => e.Trip != null && e.Trip.PassengerId == u.Id) ||
                db.PassengerEmergencies.Any(e => e.PassengerId == u.Id)))
            .ToListAsync(ct);

        return Ok(passengers);
    }

    // ---------------------------------------------------------------- choferes
    [HttpGet("drivers")]
    public async Task<ActionResult<IReadOnlyList<AdminDriverDto>>> Drivers(CancellationToken ct)
    {
        var drivers = await db.Users.AsNoTracking()
            .Include(u => u.DriverProfile)
            .Where(u => u.Role == UserRole.Driver)
            .OrderBy(u => u.FullName)
            .ToListAsync(ct);

        return Ok(drivers.Select(u => u.ToAdminDriverDto()).ToList());
    }

    [HttpPost("drivers")]
    public async Task<ActionResult<AdminDriverDto>> CreateDriver(CreateDriverRequest request, CancellationToken ct)
    {
        var phone = PhoneNumbers.Normalize(request.Phone);
        var email = request.Email.Trim().ToLowerInvariant();

        if (await PhoneExistsAsync(phone, excludeUserId: null, ct))
            return Problem(statusCode: 409, title: "Teléfono ya registrado");

        if (await db.Users.AnyAsync(u => u.Email == email, ct))
            return Problem(statusCode: 409, title: "Correo ya registrado");

        if (await db.DriverProfiles.AnyAsync(d => d.LicensePlate == request.LicensePlate.Trim().ToUpper(), ct))
            return Problem(statusCode: 409, title: "Placa ya registrada");

        var user = new User
        {
            Phone = phone,
            Email = email,
            FullName = request.FullName.Trim(),
            Role = UserRole.Driver,
            PhoneVerifiedAtUtc = DateTime.UtcNow,
            DriverProfile = new DriverProfile
            {
                LicensePlate = request.LicensePlate.Trim().ToUpperInvariant(),
                UnitType = UnitTypes.Normalize(request.UnitType) ?? request.UnitType.Trim(),
                CurrentZone = request.CurrentZone.Trim(),
                Status = DriverStatus.Offline,
                IsApproved = true,
                AcceptsSinpe = true,
                AcceptsPets = true
            }
        };

        user.PasswordHash = hasher.HashPassword(user, request.Password);

        db.Users.Add(user);
        await db.SaveChangesAsync(ct);

        await audit.LogAsync("admin.driver_create", "User", user.Id.ToString(), ct: ct);

        return CreatedAtAction(nameof(Drivers), new { id = user.Id }, user.ToAdminDriverDto());
    }

    private sealed record DriverMutationOutcome(
        AdminDriverDto? Driver,
        bool NotFound,
        string? ConflictTitle,
        IReadOnlyList<Guid> CancelledTripIds,
        bool PasswordChanged,
        bool MustDisconnect);

    [HttpPut("drivers/{id:guid}")]
    public async Task<ActionResult<AdminDriverDto>> UpdateDriver(
        Guid id, UpdateDriverRequest request, CancellationToken ct)
    {
        var strategy = db.Database.CreateExecutionStrategy();

        var outcome = await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var user = await db.Users.Include(u => u.DriverProfile)
                .SingleOrDefaultAsync(u => u.Id == id && u.Role == UserRole.Driver, ct);

            if (user?.DriverProfile is null)
            {
                await tx.RollbackAsync(ct);
                return new DriverMutationOutcome(null, true, null, [], false, false);
            }

            if (request.Phone is not null)
            {
                var phone = PhoneNumbers.Normalize(request.Phone);
                var currentPhone = PhoneNumbers.Normalize(user.Phone);
                var isSamePhone = phone == user.Phone || phone == currentPhone;

                if (!isSamePhone)
                {
                    if (await PhoneExistsAsync(phone, excludeUserId: id, ct))
                    {
                        await tx.RollbackAsync(ct);
                        return new DriverMutationOutcome(null, false, "Teléfono ya registrado", [], false, false);
                    }
                    user.Phone = phone;
                }
                else if (user.Phone != phone && !await PhoneExistsAsync(phone, excludeUserId: id, ct))
                {
                    // Mismo número guardado en formato legado y el canónico está libre:
                    // se normaliza sin tocar el caso de colisión legado+canónica.
                    user.Phone = phone;
                }
            }

            if (request.Email is not null)
            {
                var email = request.Email.Trim().ToLowerInvariant();
                if (await db.Users.AnyAsync(u => u.Email == email && u.Id != id, ct))
                {
                    await tx.RollbackAsync(ct);
                    return new DriverMutationOutcome(null, false, "Correo ya registrado", [], false, false);
                }
                user.Email = email;
            }

            if (request.FullName is not null) user.FullName = request.FullName.Trim();
            if (request.UnitType is not null)
                user.DriverProfile.UnitType = UnitTypes.Normalize(request.UnitType) ?? request.UnitType.Trim();
            if (request.CurrentZone is not null) user.DriverProfile.CurrentZone = request.CurrentZone.Trim();
            if (request.IsApproved is not null) user.DriverProfile.IsApproved = request.IsApproved.Value;
            if (request.IsActive is not null) user.IsActive = request.IsActive.Value;

            var passwordChanged = false;
            if (request.Password is not null)
            {
                user.PasswordHash = hasher.HashPassword(user, request.Password);
                user.FailedLoginCount = 0;
                user.LockoutEndUtc = null;
                passwordChanged = true;
            }

            // Un chofer desactivado o no aprobado no debe quedar disponible ni con
            // viajes activos: se libera su estado, se cancelan sus viajes Accepted/
            // InProgress y se revocan sus refresh tokens. Todo ocurre en la misma
            // transacción que el cambio de cuenta.
            var blocked = !user.IsActive || !user.DriverProfile.IsApproved;
            if (blocked) user.DriverProfile.Status = DriverStatus.Offline;

            user.UpdatedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);

            var cancelledTripIds = blocked
                ? await CancelActiveTripsAsync(user.Id, ct)
                : [];

            if (blocked || passwordChanged)
                await tokens.RevokeAllForUserAsync(user.Id, ct);

            await tx.CommitAsync(ct);
            return new DriverMutationOutcome(
                user.ToAdminDriverDto(), false, null, cancelledTripIds, passwordChanged, blocked);
        });

        if (outcome.NotFound) return NotFound();
        if (outcome.ConflictTitle is not null)
            return Problem(statusCode: 409, title: outcome.ConflictTitle);

        if (outcome.MustDisconnect)
            await realtime.DisconnectUserAsync(id, ct);

        var details = new List<string>();
        if (outcome.CancelledTripIds.Count > 0)
            details.Add($"viajes cancelados: {string.Join(", ", outcome.CancelledTripIds)}");
        if (outcome.PasswordChanged)
            details.Add("contraseña actualizada");

        await audit.LogAsync("admin.driver_update", "User", id.ToString(),
            details.Count > 0 ? string.Join("; ", details) : null, ct: ct);
        await AuditAndNotifyCancelledTripsAsync(outcome.CancelledTripIds, ct);

        return Ok(outcome.Driver);
    }

    /// <summary>
    /// Restablece la contraseña de un chofer o administrador. Los pasajeros
    /// (cuentas OTP sin contraseña) no son elegibles y se rechazan con 409.
    /// </summary>
    [HttpPost("users/{id:guid}/reset-password")]
    public async Task<IActionResult> ResetPassword(
        Guid id, AdminResetPasswordRequest request, CancellationToken ct)
    {
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == id, ct);
        if (user is null) return NotFound();

        if (user.Role == UserRole.Passenger || string.IsNullOrEmpty(user.PasswordHash))
        {
            return Problem(statusCode: StatusCodes.Status409Conflict,
                title: "Usuario sin contraseña",
                detail: "Solo se puede restablecer la contraseña de choferes y administradores.");
        }

        user.PasswordHash = hasher.HashPassword(user, request.NewPassword);
        user.UpdatedAtUtc = DateTime.UtcNow;
        user.FailedLoginCount = 0;
        user.LockoutEndUtc = null;
        await db.SaveChangesAsync(ct);

        await tokens.RevokeAllForUserAsync(user.Id, ct);
        await audit.LogAsync("admin.password_reset", "User", user.Id.ToString(), ct: ct);

        return NoContent();
    }

    /// <summary>Borrado lógico: conserva el histórico de viajes y auditoría.</summary>
    [HttpDelete("drivers/{id:guid}")]
    public async Task<IActionResult> DeactivateDriver(Guid id, CancellationToken ct)
    {
        var strategy = db.Database.CreateExecutionStrategy();

        var outcome = await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var user = await db.Users.Include(u => u.DriverProfile)
                .SingleOrDefaultAsync(u => u.Id == id && u.Role == UserRole.Driver, ct);

            if (user is null)
            {
                await tx.RollbackAsync(ct);
                return new DriverMutationOutcome(null, true, null, [], false, false);
            }

            user.IsActive = false;
            user.UpdatedAtUtc = DateTime.UtcNow;
            if (user.DriverProfile is not null) user.DriverProfile.Status = DriverStatus.Offline;

            await db.SaveChangesAsync(ct);
            var cancelledTripIds = await CancelActiveTripsAsync(user.Id, ct);
            await tokens.RevokeAllForUserAsync(user.Id, ct);

            await tx.CommitAsync(ct);
            return new DriverMutationOutcome(null, false, null, cancelledTripIds, false, true);
        });

        if (outcome.NotFound) return NotFound();

        await realtime.DisconnectUserAsync(id, ct);
        await audit.LogAsync("admin.driver_deactivate", "User", id.ToString(),
            outcome.CancelledTripIds.Count > 0
                ? $"viajes cancelados: {string.Join(", ", outcome.CancelledTripIds)}"
                : null, ct);
        await AuditAndNotifyCancelledTripsAsync(outcome.CancelledTripIds, ct);

        return NoContent();
    }

    /// <summary>
    /// Cancela los viajes Accepted/InProgress del chofer dentro de la transacción
    /// actual y devuelve solo los Id realmente actualizados (OUTPUT INSERTED.Id)
    /// para auditar y notificar sin falsos positivos por carreras.
    /// </summary>
    private async Task<List<Guid>> CancelActiveTripsAsync(Guid driverId, CancellationToken ct)
    {
        var ids = new List<Guid>();
        var connection = db.Database.GetDbConnection();

        if (connection.State != ConnectionState.Open)
            await connection.OpenAsync(ct);

        await using var command = connection.CreateCommand();
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText = """
            UPDATE [Trips]
            SET [Status] = @cancelled,
                [CancelledAtUtc] = @now,
                [CancelReason] = @reason
            OUTPUT INSERTED.[Id]
            WHERE [DriverId] = @driverId
              AND ([Status] = @accepted OR [Status] = @inProgress);
            """;

        void AddParameter(string name, object value)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }

        AddParameter("@driverId", driverId);
        AddParameter("@cancelled", nameof(TripStatus.Cancelled));
        AddParameter("@accepted", nameof(TripStatus.Accepted));
        AddParameter("@inProgress", nameof(TripStatus.InProgress));
        AddParameter("@now", DateTime.UtcNow);
        AddParameter("@reason", DriverDeactivatedReason);

        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            ids.Add(reader.GetGuid(0));

        return ids;
    }

    private async Task AuditAndNotifyCancelledTripsAsync(IReadOnlyList<Guid> tripIds, CancellationToken ct)
    {
        foreach (var tripId in tripIds)
        {
            await audit.LogAsync("admin.trip_cancel", "Trip", tripId.ToString(), DriverDeactivatedReason, ct: ct);
            await realtime.TripUpdatedAsync(tripId, ct);
        }
    }

    /// <summary>
    /// Comprueba si el teléfono canónico (o su variante legada de 8 dígitos) ya
    /// está registrado en otra cuenta.
    /// </summary>
    private Task<bool> PhoneExistsAsync(string canonicalPhone, Guid? excludeUserId, CancellationToken ct)
    {
        var legacy = PhoneNumbers.LegacyLocalVariant(canonicalPhone);

        return db.Users.AnyAsync(u =>
            (u.Phone == canonicalPhone || (legacy != null && u.Phone == legacy)) &&
            (!excludeUserId.HasValue || u.Id != excludeUserId.Value), ct);
    }

    // ---------------------------------------------------------------- auditoría y métricas
    [HttpGet("audit")]
    public async Task<IActionResult> Audit(CancellationToken ct, [FromQuery] int take = 100)
    {
        take = Math.Clamp(take, 1, 500);

        var logs = await db.AuditLogs.AsNoTracking()
            .OrderByDescending(a => a.CreatedAtUtc)
            .Take(take)
            .Select(a => new
            {
                a.Id,
                a.ActorUserId,
                a.Action,
                a.Entity,
                a.EntityId,
                a.Ip,
                a.Detail,
                a.CreatedAtUtc
            })
            .ToListAsync(ct);

        return Ok(logs);
    }

    [HttpGet("stats")]
    public async Task<ActionResult<AdminStatsDto>> Stats(CancellationToken ct)
    {
        var passengers = await db.Users.CountAsync(u => u.Role == UserRole.Passenger && u.IsActive, ct);
        var drivers = await db.Users.CountAsync(u => u.Role == UserRole.Driver && u.IsActive, ct);
        var activeTrips = await db.Trips.CountAsync(
            t => t.Status == TripStatus.Accepted || t.Status == TripStatus.InProgress, ct);
        var pendingTrips = await db.Trips.CountAsync(
            t => t.Status == TripStatus.Pending && t.ExpiresAtUtc > DateTime.UtcNow, ct);
        var emergencies = await db.EmergencyAlerts.CountAsync(a => a.IsActive, ct);
        // Métrica elegida: emergencias de pasajeros creadas en las últimas 24 horas.
        var since = DateTime.UtcNow.AddHours(-24);
        var passengerEmergenciesLast24h = await db.PassengerEmergencies
            .CountAsync(e => e.CreatedAtUtc >= since, ct);

        return Ok(new AdminStatsDto(
            passengers, drivers, activeTrips, pendingTrips, emergencies, passengerEmergenciesLast24h));
    }
}
