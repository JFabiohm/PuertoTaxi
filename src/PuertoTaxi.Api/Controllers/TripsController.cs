using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PuertoTaxi.Api.Configuration;
using PuertoTaxi.Api.Contracts;
using PuertoTaxi.Api.Data;
using PuertoTaxi.Api.Domain;
using PuertoTaxi.Api.Mapping;
using PuertoTaxi.Api.Realtime;
using PuertoTaxi.Api.Security;
using PuertoTaxi.Api.Services;

namespace PuertoTaxi.Api.Controllers;

[ApiController]
[Route("api/trips")]
[Authorize]
[Produces("application/json")]
public sealed class TripsController(
    AppDbContext db,
    CurrentUser current,
    IOptions<AppOptions> appOptions,
    IRealtimeNotifier realtime,
    AuditService audit) : ControllerBase
{
    private readonly AppOptions _app = appOptions.Value;

    // ---------------------------------------------------------------- crear
    [HttpPost]
    [Authorize(Policy = Policies.PassengerOnly)]
    public async Task<ActionResult<TripDto>> Create(CreateTripRequest request, CancellationToken ct)
    {
        var passengerId = current.RequireId();

        // Comprobación previa amigable. La garantía real contra carreras es el
        // índice único filtrado UX_Trips_PassengerId_Active (ver catch abajo).
        var hasActiveTrip = await db.Trips.AnyAsync(
            t => t.PassengerId == passengerId &&
                 (t.Status == TripStatus.Pending ||
                  t.Status == TripStatus.Accepted ||
                  t.Status == TripStatus.InProgress), ct);

        if (hasActiveTrip) return ActiveTripConflict();

        var trip = new Trip
        {
            PassengerId = passengerId,
            Zone = request.Zone.Trim(),
            ExactAddress = request.ExactAddress.Trim(),
            PaymentMethod = request.PaymentMethod,
            HasPet = request.HasPet,
            MariaStyle = string.IsNullOrWhiteSpace(request.MariaStyle) ? "TIQUETE Y FECHA AL DIA" : request.MariaStyle.Trim(),
            UnitType = UnitTypes.Normalize(request.UnitType) ?? UnitTypes.Any,
            PickupLatitude = RoundCoordinate(request.PickupLatitude),
            PickupLongitude = RoundCoordinate(request.PickupLongitude),
            Status = TripStatus.Pending,
            ExpiresAtUtc = DateTime.UtcNow.AddSeconds(_app.PendingTripSeconds)
        };

        db.Trips.Add(trip);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUniqueActiveTripViolation(ex))
        {
            // Otra petición simultánea del mismo pasajero ganó la inserción.
            // Se suelta la entidad para no dejar basura en el tracker si el
            // DbContext se reutilizara; no se audita ni notifica un viaje fallido.
            db.Entry(trip).State = EntityState.Detached;
            return ActiveTripConflict();
        }

        await audit.LogAsync("trip.create", "Trip", trip.Id.ToString(), ct: ct);
        await realtime.TripCreatedAsync(trip.Id, trip.Zone, ct);

        var dto = trip.ToTripDto() with { ExactAddress = trip.ExactAddress };
        return CreatedAtAction(nameof(Get), new { id = trip.Id }, dto);
    }

    // ---------------------------------------------------------------- mis viajes
    [HttpGet("me")]
    public async Task<ActionResult<IReadOnlyList<TripDto>>> Mine(CancellationToken ct, [FromQuery] int take = 50)
    {
        take = Math.Clamp(take, 1, 100);
        var me = current.RequireId();

        IQueryable<Trip> query = db.Trips.AsNoTracking()
            .Include(t => t.Passenger)
            .Include(t => t.Driver).ThenInclude(d => d!.DriverProfile);

        query = current.IsAdmin
            ? query
            : current.IsDriver
                ? query.Where(t => t.DriverId == me)
                : query.Where(t => t.PassengerId == me);

        var trips = await query
            .OrderByDescending(t => t.CreatedAtUtc)
            .Take(take)
            .ToListAsync(ct);

        return Ok(trips.Select(t => t.ToTripDto()).ToList());
    }

    // ---------------------------------------------------------------- resumen de ganancias
    [HttpGet("me/summary")]
    [Authorize(Policy = Policies.DriverOnly)]
    public async Task<ActionResult<DriverEarningsDto>> MySummary(CancellationToken ct)
    {
        var me = current.RequireId();
        // Costa Rica no tiene horario de verano (UTC-6 todo el año): el día local
        // empieza a las 06:00 UTC y el mes local el día 1 a las 06:00 UTC. Un viaje
        // sin precio cuenta como 0, no como error.
        var localNow = DateTime.UtcNow.AddHours(-6);
        var todayStartUtc = localNow.Date.AddHours(6);
        var monthStartUtc = new DateTime(localNow.Year, localNow.Month, 1).AddHours(6);

        var completed = db.Trips.AsNoTracking()
            .Where(t => t.DriverId == me && t.Status == TripStatus.Completed);

        var completedTrips = await completed.CountAsync(ct);
        var totalEarned = await completed.SumAsync(t => t.Price ?? 0m, ct);

        var completedThisMonthQuery = completed
            .Where(t => t.CompletedAtUtc != null && t.CompletedAtUtc >= monthStartUtc);
        var completedThisMonth = await completedThisMonthQuery.CountAsync(ct);
        var earnedThisMonth = await completedThisMonthQuery.SumAsync(t => t.Price ?? 0m, ct);

        var completedTodayQuery = completed
            .Where(t => t.CompletedAtUtc != null && t.CompletedAtUtc >= todayStartUtc);
        var completedToday = await completedTodayQuery.CountAsync(ct);
        var earnedToday = await completedTodayQuery.SumAsync(t => t.Price ?? 0m, ct);

        return Ok(new DriverEarningsDto(
            completedTrips,
            totalEarned,
            completedThisMonth,
            earnedThisMonth,
            completedToday,
            earnedToday));
    }

    // ---------------------------------------------------------------- bolsa de pendientes
    [HttpGet("available")]
    [Authorize(Policy = Policies.DriverOnly)]
    public async Task<ActionResult<IReadOnlyList<TripDto>>> Available(CancellationToken ct)
    {
        var me = current.RequireId();
        var profile = await db.DriverProfiles.AsNoTracking().SingleOrDefaultAsync(d => d.UserId == me, ct);

        // La cuenta activa ya se validó en el token; aquí basta con la aprobación.
        if (profile is null || !profile.IsApproved)
            return Problem(statusCode: 403, title: "Cuenta no aprobada");

        // Solo se muestran viajes compatibles con las preferencias del chofer:
        // mascota, pago SINPE y tipo de unidad (CUALQUIERA comodín; SEDÁN legado
        // equivale a SEDAN). Si el perfil no tiene preferencias cargadas, sus
        // valores por defecto (false) se respetan igual que en Accept.
        var now = DateTime.UtcNow;
        var allowedUnits = UnitTypes.EquivalentStoredValues(profile.UnitType);
        var acceptsPets = profile.AcceptsPets;
        var acceptsSinpe = profile.AcceptsSinpe;

        var trips = await db.Trips.AsNoTracking()
            .Where(t => t.Status == TripStatus.Pending
                        && t.DriverId == null
                        && t.ExpiresAtUtc > now
                        && t.PassengerId != me
                        && (!t.HasPet || acceptsPets)
                        && (t.PaymentMethod != PaymentMethod.Sinpe || acceptsSinpe)
                        && allowedUnits.Contains(t.UnitType.Trim().ToUpper()))
            .OrderBy(t => t.CreatedAtUtc)
            .Take(20)
            .ToListAsync(ct);

        // La dirección exacta y las coordenadas NO se revelan hasta aceptar el
        // viaje: así no se filtra el punto exacto de recogida en la bolsa.
        return Ok(trips.Select(t => t.ToTripDto() with
        {
            ExactAddress = "Se revela al aceptar el viaje",
            PassengerPhoneMasked = null,
            PickupLatitude = null,
            PickupLongitude = null
        }).ToList());
    }

    // ---------------------------------------------------------------- detalle
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<TripDto>> Get(Guid id, CancellationToken ct)
    {
        var trip = await LoadAsync(id, ct);
        if (trip is null) return NotFound();
        if (!CanAccess(trip)) return NotFound(); // 404 en vez de 403: no confirmamos que exista.
        return Ok(trip.ToTripDto());
    }

    // ---------------------------------------------------------------- aceptar
    [HttpPost("{id:guid}/accept")]
    [Authorize(Policy = Policies.DriverOnly)]
    public async Task<ActionResult<TripDto>> Accept(Guid id, CancellationToken ct)
    {
        var me = current.RequireId();
        var now = DateTime.UtcNow;

        // Validación temprana de compatibilidad antes de reclamar el viaje. Si
        // el chofer no tiene perfil, se deja seguir el flujo atómico existente
        // (terminará en 409 "No disponible").
        var profile = await db.DriverProfiles.AsNoTracking()
            .SingleOrDefaultAsync(d => d.UserId == me, ct);
        if (profile is not null)
        {
            var candidate = await db.Trips.AsNoTracking()
                .SingleOrDefaultAsync(t => t.Id == id, ct);
            if (candidate is not null && !IsCompatible(candidate, profile))
            {
                return Problem(statusCode: 409, title: "Viaje incompatible con tus preferencias",
                    detail: IncompatibilityDetail(candidate, profile));
            }
        }

        // La estrategia de reintentos de SQL Server exige que las transacciones
        // manuales se ejecuten dentro de ella.
        var strategy = db.Database.CreateExecutionStrategy();

        var outcome = await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            // 1) Reclamo atómico del chofer (evita que tome dos viajes a la vez).
            var driverClaimed = await db.DriverProfiles
                .Where(d => d.UserId == me && d.IsApproved && d.Status == DriverStatus.Available)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(d => d.Status, DriverStatus.OnTrip)
                    .SetProperty(d => d.LastSeenUtc, now), ct);

            if (driverClaimed == 0)
            {
                await tx.RollbackAsync(ct);
                return "driver_unavailable";
            }

            // 2) Reclamo atómico del viaje.
            var claimed = await db.Trips
                .Where(t => t.Id == id
                            && t.Status == TripStatus.Pending
                            && t.DriverId == null
                            && t.ExpiresAtUtc > now
                            && t.PassengerId != me)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(t => t.DriverId, me)
                    .SetProperty(t => t.Status, TripStatus.Accepted)
                    .SetProperty(t => t.AcceptedAtUtc, now), ct);

            if (claimed == 0)
            {
                // Revertimos el estado del chofer.
                await db.DriverProfiles
                    .Where(d => d.UserId == me && d.Status == DriverStatus.OnTrip)
                    .ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, DriverStatus.Available), ct);

                await tx.RollbackAsync(ct);
                return "trip_unavailable";
            }

            await tx.CommitAsync(ct);
            return "ok";
        });

        if (outcome == "driver_unavailable")
            return Problem(statusCode: 409, title: "No disponible",
                detail: "Debes estar aprobado y en estado Available para tomar un viaje.");

        if (outcome != "ok")
            return Problem(statusCode: 409, title: "Viaje no disponible",
                detail: "Otro taxista lo tomó o expiró.");

        await audit.LogAsync("trip.accept", "Trip", id.ToString(), ct: ct);

        var trip = await LoadAsync(id, ct);
        await realtime.TripUpdatedAsync(id, ct);

        return Ok(trip!.ToTripDto());
    }

    // ---------------------------------------------------------------- iniciar
    [HttpPost("{id:guid}/start")]
    [Authorize(Policy = Policies.DriverOnly)]
    public async Task<ActionResult<TripDto>> Start(Guid id, CancellationToken ct)
    {
        var me = current.RequireId();
        var now = DateTime.UtcNow;

        var rows = await db.Trips
            .Where(t => t.Id == id && t.DriverId == me && t.Status == TripStatus.Accepted)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.Status, TripStatus.InProgress)
                .SetProperty(t => t.StartedAtUtc, now), ct);

        if (rows == 0) return Problem(statusCode: 409, title: "Transición inválida");

        await realtime.TripUpdatedAsync(id, ct);
        return Ok((await LoadAsync(id, ct))!.ToTripDto());
    }

    // ---------------------------------------------------------------- completar
    [HttpPost("{id:guid}/complete")]
    [Authorize(Policy = Policies.DriverOnly)]
    public async Task<ActionResult<TripDto>> Complete(Guid id, CompleteTripRequest request, CancellationToken ct)
    {
        var me = current.RequireId();
        var now = DateTime.UtcNow;

        var strategy = db.Database.CreateExecutionStrategy();

        var outcome = await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var rows = await db.Trips
                .Where(t => t.Id == id && t.DriverId == me && t.Status == TripStatus.InProgress)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(t => t.Status, TripStatus.Completed)
                    .SetProperty(t => t.CompletedAtUtc, now)
                    .SetProperty(t => t.Price, request.Price), ct);

            if (rows == 0)
            {
                await tx.RollbackAsync(ct);
                return "invalid";
            }

            await db.DriverProfiles
                .Where(d => d.UserId == me)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(d => d.Status, DriverStatus.Available)
                    .SetProperty(d => d.LastSeenUtc, now), ct);

            await tx.CommitAsync(ct);
            return "ok";
        });

        if (outcome != "ok")
            return Problem(statusCode: 409, title: "Transición inválida");

        await audit.LogAsync("trip.complete", "Trip", id.ToString(), ct: ct);
        await realtime.TripUpdatedAsync(id, ct);

        return Ok((await LoadAsync(id, ct))!.ToTripDto());
    }

    // ---------------------------------------------------------------- cancelar
    [HttpPost("{id:guid}/cancel")]
    public async Task<ActionResult<TripDto>> Cancel(Guid id, CancelTripRequest request, CancellationToken ct)
    {
        var me = current.RequireId();
        var reason = string.IsNullOrWhiteSpace(request.Reason)
            ? null
            : request.Reason.Trim()[..Math.Min(request.Reason.Trim().Length, 200)];

        // La cancelación no usa entidades rastreadas: se lee sin tracking y se
        // actualiza con UPDATE condicional. Así, si la execution strategy reintenta
        // tras un deadlock/error transitorio, el intento arranca con estado limpio
        // y no confunde un viaje ya modificado en memoria con un 409 falso.
        var strategy = db.Database.CreateExecutionStrategy();
        var outcome = await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var trip = await db.Trips.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, ct);
            if (trip is null || !CanAccess(trip))
            {
                await tx.RollbackAsync(ct);
                return "not_found";
            }

            if (trip.Status is TripStatus.Completed or TripStatus.Cancelled)
            {
                await tx.RollbackAsync(ct);
                return "finished";
            }

            var isPassenger = trip.PassengerId == me;
            var isDriver = trip.DriverId == me;

            // El pasajero solo puede cancelar antes de que arranque el viaje.
            if (!current.IsAdmin && !isDriver && isPassenger &&
                trip.Status is not (TripStatus.Pending or TripStatus.Accepted))
            {
                await tx.RollbackAsync(ct);
                return "passenger_forbidden";
            }

            var now = DateTime.UtcNow;
            var pendingUpdate = db.Trips
                .Where(t => t.Id == id &&
                            (t.Status == TripStatus.Pending ||
                             t.Status == TripStatus.Accepted ||
                             t.Status == TripStatus.InProgress));

            // El pasajero (que no es el chofer ni admin) no puede tocar InProgress.
            if (!current.IsAdmin && !isDriver)
            {
                pendingUpdate = pendingUpdate.Where(t =>
                    t.Status == TripStatus.Pending || t.Status == TripStatus.Accepted);
            }

            var rows = await pendingUpdate.ExecuteUpdateAsync(s => s
                .SetProperty(t => t.Status, TripStatus.Cancelled)
                .SetProperty(t => t.CancelledAtUtc, now)
                .SetProperty(t => t.CancelReason, reason), ct);

            if (rows == 0)
            {
                // Otro proceso cambió el viaje entre la lectura y el UPDATE.
                // Se clasifica el estado real para devolver el código correcto.
                var latest = await db.Trips.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, ct);
                await tx.RollbackAsync(ct);

                if (latest is null) return "not_found";
                if (latest.Status is TripStatus.Completed or TripStatus.Cancelled) return "finished";
                if (!current.IsAdmin && latest.DriverId != me && latest.PassengerId == me &&
                    latest.Status is not (TripStatus.Pending or TripStatus.Accepted))
                    return "passenger_forbidden";
                return "conflict";
            }

            if (trip.DriverId is not null)
            {
                await db.DriverProfiles
                    .Where(d => d.UserId == trip.DriverId && d.Status == DriverStatus.OnTrip)
                    .ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, DriverStatus.Available), ct);
            }

            await tx.CommitAsync(ct);
            return "ok";
        });

        if (outcome == "not_found") return NotFound();
        if (outcome == "finished")
            return Problem(statusCode: 409, title: "El viaje ya terminó");
        if (outcome == "passenger_forbidden")
            return Problem(statusCode: 403, title: "No puedes cancelar un viaje en curso");
        if (outcome == "conflict")
            return Problem(statusCode: 409, title: "El viaje cambió de estado",
                detail: "El viaje fue actualizado por otra operación. Intenta de nuevo.");

        await audit.LogAsync("trip.cancel", "Trip", id.ToString(), ct: ct);
        await realtime.TripUpdatedAsync(id, ct);

        return Ok((await LoadAsync(id, ct))!.ToTripDto());
    }

    // ---------------------------------------------------------------- chat
    [HttpGet("{id:guid}/messages")]
    [EnableRateLimiting("chat")]
    public async Task<ActionResult<IReadOnlyList<MessageDto>>> Messages(Guid id, CancellationToken ct)
    {
        var trip = await db.Trips.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, ct);
        if (trip is null || !CanAccess(trip)) return NotFound();

        var messages = await db.TripMessages.AsNoTracking()
            .Where(m => m.TripId == id)
            .OrderBy(m => m.CreatedAtUtc)
            .Take(200)
            .ToListAsync(ct);

        // El listado puede traer hasta 200 mensajes: se omite el payload de audio
        // (HasAudio indica que existe) para no devolver megabytes por petición.
        return Ok(messages.Select(m => m.ToMessageDto(includeAudio: false)).ToList());
    }

    [HttpPost("{id:guid}/messages")]
    [EnableRateLimiting("chat")]
    public async Task<ActionResult<MessageDto>> SendMessage(Guid id, SendMessageRequest request, CancellationToken ct)
    {
        var me = current.RequireId();
        var trip = await db.Trips.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, ct);

        if (trip is null || !CanAccess(trip)) return NotFound();

        if (trip.Status is not (TripStatus.Accepted or TripStatus.InProgress))
            return Problem(statusCode: 409, title: "El chat no está disponible",
                detail: "Solo se puede chatear durante un viaje activo.");

        var isPassenger = trip.PassengerId == me;
        var isDriver = trip.DriverId == me;
        if (!isPassenger && !isDriver)
            return Forbid(); // un admin no escribe en el chat del viaje

        var message = new TripMessage
        {
            TripId = id,
            SenderId = me,
            SenderRole = isDriver ? MessageSenderRole.Driver : MessageSenderRole.Passenger,
            Text = string.IsNullOrWhiteSpace(request.Text) ? null : request.Text.Trim(),
            AudioData = string.IsNullOrWhiteSpace(request.AudioData) ? null : request.AudioData
        };

        db.TripMessages.Add(message);
        await db.SaveChangesAsync(ct);

        var dto = message.ToMessageDto();
        await realtime.MessageAsync(id, dto, ct);

        return Ok(dto);
    }

    // ---------------------------------------------------------------- helpers
    private async Task<Trip?> LoadAsync(Guid id, CancellationToken ct) =>
        await db.Trips
            .Include(t => t.Passenger)
            .Include(t => t.Driver).ThenInclude(d => d!.DriverProfile)
            .SingleOrDefaultAsync(t => t.Id == id, ct);

    private bool CanAccess(Trip trip)
    {
        var me = current.RequireId();
        return current.IsAdmin || trip.PassengerId == me || trip.DriverId == me;
    }

    private ObjectResult ActiveTripConflict() => Problem(
        statusCode: StatusCodes.Status409Conflict,
        title: "Ya tienes un viaje activo",
        detail: "Solo puedes tener un viaje activo a la vez. Espera a que termine o cancélalo antes de pedir otro.");

    /// <summary>
    /// Regla única de compatibilidad viaje/chofer usada por Available y Accept.
    /// </summary>
    private static bool IsCompatible(Trip trip, DriverProfile profile)
    {
        if (trip.HasPet && !profile.AcceptsPets) return false;
        if (trip.PaymentMethod == PaymentMethod.Sinpe && !profile.AcceptsSinpe) return false;

        var tripUnit = UnitTypes.CanonicalOrRaw(trip.UnitType, UnitTypes.Any);
        var driverUnit = UnitTypes.CanonicalOrRaw(profile.UnitType, UnitTypes.Any);
        return tripUnit == UnitTypes.Any || tripUnit == driverUnit;
    }

    private static string IncompatibilityDetail(Trip trip, DriverProfile profile)
    {
        var reasons = new List<string>();

        if (trip.HasPet && !profile.AcceptsPets)
            reasons.Add("el pasajero viaja con mascota y no aceptas mascotas");

        if (trip.PaymentMethod == PaymentMethod.Sinpe && !profile.AcceptsSinpe)
            reasons.Add("el pago es por SINPE y no aceptas SINPE");

        var tripUnit = UnitTypes.CanonicalOrRaw(trip.UnitType, UnitTypes.Any);
        var driverUnit = UnitTypes.CanonicalOrRaw(profile.UnitType, UnitTypes.Any);
        if (tripUnit != UnitTypes.Any && tripUnit != driverUnit)
            reasons.Add($"el viaje requiere unidad {tripUnit} y tu unidad es {driverUnit}");

        return reasons.Count == 0
            ? "El viaje no coincide con tus preferencias."
            : $"No puedes tomar este viaje: {string.Join("; ", reasons)}.";
    }

    /// <summary>Detecta violación de índice único en SQL Server (2601/2627).</summary>
    private static bool IsUniqueActiveTripViolation(DbUpdateException ex)
    {
        for (Exception? inner = ex.InnerException; inner is not null; inner = inner.InnerException)
        {
            if (inner is SqlException sql && sql.Number is 2601 or 2627)
                return true;
        }
        return false;
    }

    // La columna es decimal(9,6): redondea en servidor para que la respuesta
    // de creación coincida con lo que luego devuelve la base de datos.
    private static decimal? RoundCoordinate(decimal? value) =>
        value is null ? null : Math.Round(value.Value, 6, MidpointRounding.AwayFromZero);
}
