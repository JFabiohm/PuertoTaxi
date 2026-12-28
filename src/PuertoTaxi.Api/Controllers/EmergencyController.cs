using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PuertoTaxi.Api.Contracts;
using PuertoTaxi.Api.Data;
using PuertoTaxi.Api.Domain;
using PuertoTaxi.Api.Mapping;
using PuertoTaxi.Api.Realtime;
using PuertoTaxi.Api.Security;
using PuertoTaxi.Api.Services;

namespace PuertoTaxi.Api.Controllers;

[ApiController]
[Route("api/emergency")]
[Authorize]
[Produces("application/json")]
public sealed class EmergencyController(
    AppDbContext db,
    CurrentUser current,
    IRealtimeNotifier realtime,
    IWhatsAppSender whatsapp,
    AuditService audit,
    ILogger<EmergencyController> logger) : ControllerBase
{
    private const int MaxDeliveryErrorLength = 300;
    private const string UnconfiguredChannelError = "Canal de WhatsApp no configurado";
    private const string DeliveryFailureError = "No se pudo enviar la emergencia por WhatsApp.";
    private const string CallEmergencyDetail = "Llama al 9-1-1.";

    [HttpPost("passenger")]
    [Authorize(Policy = Policies.PassengerOnly)]
    public async Task<IActionResult> Passenger(PassengerEmergencyRequest request, CancellationToken ct)
    {
        var passengerId = current.RequireId();
        var description = request.Description.Trim();

        // Primero se guarda el reporte y su auditoría: aunque luego falle el
        // canal de WhatsApp, la central debe poder verlo en el panel admin.
        var emergency = new PassengerEmergency
        {
            PassengerId = passengerId,
            Description = description,
            Latitude = request.Latitude,
            Longitude = request.Longitude
        };

        db.PassengerEmergencies.Add(emergency);
        await db.SaveChangesAsync(ct);
        await audit.LogAsync("passenger.emergency.created", "PassengerEmergency",
            emergency.Id.ToString(), ct: ct);

        if (!whatsapp.IsConfigured)
        {
            logger.LogError("Emergencia de pasajero {EmergencyId} sin canal de WhatsApp configurado.",
                emergency.Id);

            emergency.DeliveryStatus = EmergencyDeliveryStatus.Failed;
            emergency.DeliveryError = UnconfiguredChannelError;
            await db.SaveChangesAsync(ct);
            await audit.LogAsync("passenger.emergency.failed", "PassengerEmergency",
                emergency.Id.ToString(), UnconfiguredChannelError, ct);

            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Emergencia no disponible",
                detail: $"El canal de emergencia no está configurado. {CallEmergencyDetail}");
        }

        try
        {
            await whatsapp.SendPassengerEmergencyAsync(
                description, request.Latitude, request.Longitude, ct);

            emergency.DeliveryStatus = EmergencyDeliveryStatus.Sent;
            emergency.DeliveredAtUtc = DateTime.UtcNow;
            emergency.DeliveryError = null;
            await db.SaveChangesAsync(ct);
            await audit.LogAsync("passenger.emergency.sent", "PassengerEmergency",
                emergency.Id.ToString(), ct: ct);

            // Se conserva `sent` por compatibilidad con el frontend actual.
            return Ok(new { sent = true, emergencyId = emergency.Id });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "No se pudo enviar la emergencia de pasajero {EmergencyId} por WhatsApp.",
                emergency.Id);

            // Se usa un mensaje genérico para no filtrar tokens, URLs ni detalles
            // internos del proveedor al campo visible del panel admin.
            var deliveryError = TruncateDeliveryError(DeliveryFailureError);
            emergency.DeliveryStatus = EmergencyDeliveryStatus.Failed;
            emergency.DeliveryError = deliveryError;
            await db.SaveChangesAsync(CancellationToken.None);
            await audit.LogAsync("passenger.emergency.failed", "PassengerEmergency",
                emergency.Id.ToString(), deliveryError, CancellationToken.None);

            return Problem(statusCode: StatusCodes.Status502BadGateway,
                title: "Emergencia no enviada",
                detail: $"No se pudo avisar a la central por WhatsApp. La emergencia quedó registrada. {CallEmergencyDetail}");
        }
    }

    /// <summary>Emergencias de pasajeros recientes (solo central/admin).</summary>
    [HttpGet("passenger")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<ActionResult<IReadOnlyList<PassengerEmergencyDto>>> PassengerList(
        CancellationToken ct, [FromQuery] int take = 100)
    {
        take = Math.Clamp(take, 1, 100);

        var emergencies = await db.PassengerEmergencies.AsNoTracking()
            .Include(e => e.Passenger)
            .OrderByDescending(e => e.CreatedAtUtc)
            .Take(take)
            .ToListAsync(ct);

        return Ok(emergencies.Select(e => e.ToPassengerEmergencyDto()).ToList());
    }

    private static string TruncateDeliveryError(string value)
    {
        var clean = new string(value.Where(c => !char.IsControl(c)).ToArray());
        return clean.Length <= MaxDeliveryErrorLength ? clean : clean[..MaxDeliveryErrorLength];
    }

    /// <summary>Botón de pánico (10-33). Solo un chofer puede dispararlo.</summary>
    [HttpPost]
    [Authorize(Policy = Policies.DriverOnly)]
    public async Task<ActionResult<EmergencyDto>> Trigger(CreateEmergencyRequest request, CancellationToken ct)
    {
        var me = current.RequireId();

        // Idempotente: si ya hay una alerta activa de este chofer, se actualiza
        // esa misma fila en lugar de crear otra (o devolver una ubicación vieja).
        var existing = await db.EmergencyAlerts
            .Include(a => a.Driver).ThenInclude(d => d.DriverProfile)
            .Where(a => a.DriverId == me && a.IsActive)
            .OrderByDescending(a => a.CreatedAtUtc)
            .FirstOrDefaultAsync(ct);

        // Validar el viaje explícito antes de crear o actualizar nada.
        var tripId = request.TripId;

        if (tripId is not null)
        {
            var ownsTrip = await db.Trips.AnyAsync(
                t => t.Id == tripId && t.DriverId == me &&
                     (t.Status == TripStatus.Accepted || t.Status == TripStatus.InProgress), ct);

            if (!ownsTrip)
                return Problem(statusCode: 400, title: "Viaje inválido",
                    detail: "Solo puedes asociar un viaje que estés atendiendo.");
        }
        else
        {
            // Sin viaje explícito, asociamos el viaje activo más reciente del chofer
            // (si existe), también cuando se actualiza una alerta ya activa.
            tripId = await db.Trips
                .Where(t => t.DriverId == me &&
                            (t.Status == TripStatus.Accepted || t.Status == TripStatus.InProgress))
                .OrderByDescending(t => t.AcceptedAtUtc)
                .ThenByDescending(t => t.CreatedAtUtc)
                .Select(t => (Guid?)t.Id)
                .FirstOrDefaultAsync(ct);
        }

        if (existing is not null)
            return Ok(await UpdateActiveExistingAsync(me, existing, tripId, request, ct));

        var alert = new EmergencyAlert
        {
            DriverId = me,
            TripId = tripId,
            Latitude = request.Latitude,
            Longitude = request.Longitude,
            Note = request.Note?.Trim()
        };

        db.EmergencyAlerts.Add(alert);
        try
        {
            await db.SaveChangesAsync(ct);

            var loaded = await db.EmergencyAlerts.AsNoTracking()
                .Include(a => a.Driver).ThenInclude(d => d.DriverProfile)
                .SingleAsync(a => a.Id == alert.Id, ct);

            var emergency = loaded.ToEmergencyDto();
            await audit.LogAsync("emergency.trigger", "EmergencyAlert", alert.Id.ToString(), ct: ct);
            await realtime.EmergencyCreatedAsync(emergency, ct);

            return Ok(emergency);
        }
        catch (Exception ex) when (IsUniqueActiveAlertViolation(ex))
        {
            // Otra activación simultánea del mismo chofer ganó la inserción.
            // Soltamos el tracker, re-leemos la alerta activa ganadora y le
            // aplicamos los datos de esta solicitud (misma fila/Id, una sola activa).
            db.ChangeTracker.Clear();

            var winner = await db.EmergencyAlerts
                .Include(a => a.Driver).ThenInclude(d => d.DriverProfile)
                .Where(a => a.DriverId == me && a.IsActive)
                .OrderByDescending(a => a.CreatedAtUtc)
                .FirstOrDefaultAsync(ct);

            if (winner is null) throw;

            return Ok(await UpdateActiveExistingAsync(me, winner, tripId, request, ct));
        }
    }

    /// <summary>
    /// Reutiliza la alerta activa del chofer y, si otra operación creó una
    /// alerta ganadora en paralelo (choque con el índice único filtrado),
    /// reintenta sobre la ganadora una vez.
    /// </summary>
    private async Task<EmergencyDto> UpdateActiveExistingAsync(
        Guid driverId,
        EmergencyAlert alert,
        Guid? tripId,
        CreateEmergencyRequest request,
        CancellationToken ct)
    {
        try
        {
            return await UpdateExistingAsync(alert, tripId, request, ct);
        }
        catch (Exception ex) when (IsUniqueActiveAlertViolation(ex))
        {
            db.ChangeTracker.Clear();

            var winner = await db.EmergencyAlerts.AsNoTracking()
                .Include(a => a.Driver).ThenInclude(d => d.DriverProfile)
                .Where(a => a.DriverId == driverId && a.IsActive)
                .OrderByDescending(a => a.CreatedAtUtc)
                .FirstOrDefaultAsync(ct);

            if (winner is null || winner.Id == alert.Id) throw;
            return await UpdateExistingAsync(winner, tripId, request, ct);
        }
    }

    private async Task<EmergencyDto> UpdateExistingAsync(
        EmergencyAlert alert,
        Guid? tripId,
        CreateEmergencyRequest request,
        CancellationToken ct)
    {
        var note = request.Note is not null ? request.Note.Trim() : alert.Note;

        // UPDATE explícito (no tracked): aunque Resolve haya desactivado la fila
        // entre la lectura y este punto, el 10-33 la deja activa y limpia los
        // campos de resolución para que un Trigger 200 nunca termine inactivo.
        await db.EmergencyAlerts
            .Where(a => a.Id == alert.Id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.TripId, tripId)
                .SetProperty(a => a.Latitude, request.Latitude)
                .SetProperty(a => a.Longitude, request.Longitude)
                .SetProperty(a => a.Note, note)
                .SetProperty(a => a.IsActive, true)
                .SetProperty(a => a.ResolvedAtUtc, (DateTime?)null)
                .SetProperty(a => a.ResolvedByUserId, (Guid?)null)
                .SetProperty(a => a.ResolutionNote, (string?)null), ct);

        var updated = await db.EmergencyAlerts.AsNoTracking()
            .Include(a => a.Driver).ThenInclude(d => d.DriverProfile)
            .SingleAsync(a => a.Id == alert.Id, ct);

        var dto = updated.ToEmergencyDto();
        await audit.LogAsync("emergency.update", "EmergencyAlert", alert.Id.ToString(), ct: ct);
        // La central recibe la alerta actualizada (mismo Id) para refrescar la ubicación.
        await realtime.EmergencyCreatedAsync(dto, ct);

        return dto;
    }

    private static bool IsUniqueActiveAlertViolation(Exception ex)
    {
        // 2601: clave duplicada en índice único; 2627: restricción UNIQUE/PRIMARY KEY.
        // Se recorre desde la propia excepción porque ExecuteUpdate puede lanzar
        // la SqlException directamente en lugar de envolverla en DbUpdateException.
        for (Exception? current = ex; current is not null; current = current.InnerException)
        {
            if (current is SqlException sql && sql.Number is 2601 or 2627)
                return true;
        }
        return false;
    }

    [HttpGet("active")]
    [Authorize(Policy = Policies.DriverOrAdmin)]
    public async Task<ActionResult<IReadOnlyList<EmergencyDto>>> Active(CancellationToken ct)
    {
        var me = current.RequireId();

        var alerts = await db.EmergencyAlerts.AsNoTracking()
            .Include(a => a.Driver).ThenInclude(d => d.DriverProfile)
            // Un chofer solo ve sus propias alertas; la central (admin) ve todas.
            .Where(a => a.IsActive && (current.IsAdmin || a.DriverId == me))
            .OrderByDescending(a => a.CreatedAtUtc)
            .ToListAsync(ct);

        return Ok(alerts.Select(a => a.ToEmergencyDto()).ToList());
    }

    /// <summary>Apagar la alarma es exclusivo de la central (admin).</summary>
    [HttpPost("{id:guid}/resolve")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> Resolve(Guid id, ResolveEmergencyRequest request, CancellationToken ct)
    {
        var me = current.RequireId();

        // La nota del admin es la de resolución; la nota original del chofer
        // (Note) se conserva intacta.
        var resolutionNote = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();

        var rows = await db.EmergencyAlerts
            .Where(a => a.Id == id && a.IsActive)
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.IsActive, false)
                .SetProperty(a => a.ResolvedAtUtc, DateTime.UtcNow)
                .SetProperty(a => a.ResolvedByUserId, me)
                .SetProperty(a => a.ResolutionNote, resolutionNote), ct);

        if (rows == 0) return NotFound();

        await audit.LogAsync("emergency.resolve", "EmergencyAlert", id.ToString(), ct: ct);
        await realtime.EmergencyResolvedAsync(id, ct);

        return NoContent();
    }
}
