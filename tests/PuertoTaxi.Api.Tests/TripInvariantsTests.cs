using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using PuertoTaxi.Api.Contracts;
using PuertoTaxi.Api.Domain;
using Xunit;

namespace PuertoTaxi.Api.Tests;

/// <summary>
/// Invariantes del ciclo de viaje (Lote 5):
///  - el chofer no puede abandonar OnTrip con un viaje activo;
///  - desactivar/desaprobar un chofer cancela sus viajes activos y lo libera;
///  - un pasajero solo puede tener un viaje activo a la vez;
///  - cancelar es seguro ante concurrencia/reintentos.
/// </summary>
public class TripInvariantsTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private const string DeactivatedReason = "Chofer desactivado por administración";

    private async Task<(HttpClient Passenger, HttpClient Driver, AdminDriverDto DriverDto, TripDto Trip)>
        NewAcceptedTripAsync(bool start = false)
    {
        var (passenger, _) = await NewPassengerAsync();
        var trip = await NewTripAsync(passenger);
        var (driver, driverDto, _) = await NewDriverAsync();

        (await driver.PostAsync($"/api/trips/{trip.Id}/accept", null)).EnsureSuccessStatusCode();
        if (start)
            (await driver.PostAsync($"/api/trips/{trip.Id}/start", null)).EnsureSuccessStatusCode();

        return (passenger, driver, driverDto, trip);
    }

    // ------------------------------------------------------------ estado del chofer
    [Fact]
    public async Task Chofer_con_viaje_InProgress_no_puede_cambiar_a_Available_ni_Offline()
    {
        var (passenger, driver, driverDto, trip) = await NewAcceptedTripAsync(start: true);

        foreach (var status in new[] { "Available", "Offline" })
        {
            var res = await driver.PatchAsJsonAsync("/api/drivers/me/status", new { status });
            Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        }

        // Sigue OnTrip y el viaje sigue InProgress.
        var afterRejected = await Factory.WithDbAsync(async db =>
        {
            var driverStatus = await db.DriverProfiles.AsNoTracking()
                .Where(d => d.UserId == driverDto.Id).Select(d => d.Status).SingleAsync();
            var tripStatus = await db.Trips.AsNoTracking()
                .Where(t => t.Id == trip.Id).Select(t => t.Status).SingleAsync();
            return (driverStatus, tripStatus);
        });
        Assert.Equal(DriverStatus.OnTrip, afterRejected.driverStatus);
        Assert.Equal(TripStatus.InProgress, afterRejected.tripStatus);

        // Al completar el viaje el chofer queda Available y ya puede pasar a Offline.
        var complete = await driver.PostAsJsonAsync($"/api/trips/{trip.Id}/complete", new { price = 5000 });
        complete.EnsureSuccessStatusCode();

        var offline = await driver.PatchAsJsonAsync("/api/drivers/me/status", new { status = "Offline" });
        Assert.Equal(HttpStatusCode.NoContent, offline.StatusCode);

        var finalStatus = await Factory.WithDbAsync(db =>
            db.DriverProfiles.AsNoTracking()
                .Where(d => d.UserId == driverDto.Id).Select(d => d.Status).SingleAsync());
        Assert.Equal(DriverStatus.Offline, finalStatus);

        // El viaje completado ya no bloquea un nuevo viaje del pasajero.
        var nextTrip = await NewTripAsync(passenger, "Calle 9, casa 1");
        Assert.Equal("Pending", nextTrip.Status);
    }

    [Fact]
    public async Task Chofer_con_viaje_Accepted_no_puede_salir_de_OnTrip_pero_tras_cancelar_si()
    {
        var (_, driver, driverDto, trip) = await NewAcceptedTripAsync();

        Assert.Equal(HttpStatusCode.Conflict,
            (await driver.PatchAsJsonAsync("/api/drivers/me/status", new { status = "Offline" })).StatusCode);

        // El chofer cancela su viaje Accepted: se libera a Available.
        var cancel = await driver.PostAsJsonAsync($"/api/trips/{trip.Id}/cancel", new { reason = "no puedo" });
        cancel.EnsureSuccessStatusCode();

        var released = await Factory.WithDbAsync(db =>
            db.DriverProfiles.AsNoTracking()
                .Where(d => d.UserId == driverDto.Id).Select(d => d.Status).SingleAsync());
        Assert.Equal(DriverStatus.Available, released);

        // Ahora sí puede pasar a Offline.
        var offline = await driver.PatchAsJsonAsync("/api/drivers/me/status", new { status = "Offline" });
        Assert.Equal(HttpStatusCode.NoContent, offline.StatusCode);
    }

    // ------------------------------------------------------------ desactivar / desaprobar
    [Fact]
    public async Task Desactivar_chofer_con_viaje_Accepted_lo_cancela_y_lo_deja_Offline()
    {
        var (_, driver, driverDto, trip) = await NewAcceptedTripAsync();
        var freshLogin = await LoginAsync(driverDto.Email, ApiFactory.DriverPassword);

        var admin = await AdminClientAsync();
        var res = await admin.PutAsJsonAsync($"/api/admin/drivers/{driverDto.Id}", new { isActive = false });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var updated = await ReadAsync<AdminDriverDto>(res);
        Assert.False(updated.IsActive);
        Assert.Equal("Offline", updated.Status.ToString());

        var state = await Factory.WithDbAsync(async db =>
        {
            var t = await db.Trips.AsNoTracking().SingleAsync(x => x.Id == trip.Id);
            var p = await db.DriverProfiles.AsNoTracking().SingleAsync(x => x.UserId == driverDto.Id);
            return (t.Status, t.CancelReason, t.CancelledAtUtc, ProfileStatus: p.Status);
        });
        Assert.Equal(TripStatus.Cancelled, state.Status);
        Assert.Equal(DeactivatedReason, state.CancelReason);
        Assert.NotNull(state.CancelledAtUtc);
        Assert.Equal(DriverStatus.Offline, state.ProfileStatus);

        // El chofer desactivado pierde el acceso de inmediato.
        Assert.Equal(HttpStatusCode.Unauthorized, (await driver.GetAsync("/api/me")).StatusCode);

        // Y sus refresh tokens quedaron revocados.
        var refresh = await Anon.PostAsJsonAsync("/api/auth/refresh",
            new { refreshToken = freshLogin.RefreshToken });
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
    }

    [Fact]
    public async Task Desactivar_chofer_con_viaje_InProgress_tambien_cancela_el_viaje()
    {
        var (_, driver, driverDto, trip) = await NewAcceptedTripAsync(start: true);

        var admin = await AdminClientAsync();
        var res = await admin.PutAsJsonAsync($"/api/admin/drivers/{driverDto.Id}", new { isActive = false });
        res.EnsureSuccessStatusCode();

        var state = await Factory.WithDbAsync(async db =>
        {
            var t = await db.Trips.AsNoTracking().SingleAsync(x => x.Id == trip.Id);
            var p = await db.DriverProfiles.AsNoTracking().SingleAsync(x => x.UserId == driverDto.Id);
            return (t.Status, t.CancelReason, ProfileStatus: p.Status);
        });
        Assert.Equal(TripStatus.Cancelled, state.Status);
        Assert.Equal(DeactivatedReason, state.CancelReason);
        Assert.Equal(DriverStatus.Offline, state.ProfileStatus);

        // El viaje cancelado ya no puede completarse (chofer sin acceso y transición inválida).
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await driver.PostAsJsonAsync($"/api/trips/{trip.Id}/complete", new { price = 1000 })).StatusCode);
    }

    [Fact]
    public async Task Desaprobar_chofer_cancela_su_viaje_Accepted_y_no_puede_operar()
    {
        var (_, driver, driverDto, trip) = await NewAcceptedTripAsync();
        var freshLogin = await LoginAsync(driverDto.Email, ApiFactory.DriverPassword);

        var admin = await AdminClientAsync();
        var res = await admin.PutAsJsonAsync($"/api/admin/drivers/{driverDto.Id}", new { isApproved = false });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var updated = await ReadAsync<AdminDriverDto>(res);
        Assert.False(updated.IsApproved);
        Assert.Equal("Offline", updated.Status.ToString());

        var state = await Factory.WithDbAsync(async db =>
        {
            var t = await db.Trips.AsNoTracking().SingleAsync(x => x.Id == trip.Id);
            var p = await db.DriverProfiles.AsNoTracking().SingleAsync(x => x.UserId == driverDto.Id);
            return (t.Status, t.CancelReason, p.IsApproved, ProfileStatus: p.Status);
        });
        Assert.Equal(TripStatus.Cancelled, state.Status);
        Assert.Equal(DeactivatedReason, state.CancelReason);
        Assert.False(state.IsApproved);
        Assert.Equal(DriverStatus.Offline, state.ProfileStatus);

        // No puede volver a ponerse disponible ni ver la bolsa de pendientes:
        // el token de un chofer no aprobado se rechaza en la autenticación (401).
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await driver.PatchAsJsonAsync("/api/drivers/me/status", new { status = "Available" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await driver.GetAsync("/api/trips/available")).StatusCode);

        // Refresh tokens revocados.
        var refresh = await Anon.PostAsJsonAsync("/api/auth/refresh",
            new { refreshToken = freshLogin.RefreshToken });
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
    }

    [Fact]
    public async Task Eliminar_chofer_con_viaje_Accepted_tambien_lo_cancela()
    {
        var (_, driver, driverDto, trip) = await NewAcceptedTripAsync();

        var admin = await AdminClientAsync();
        var delete = await admin.DeleteAsync($"/api/admin/drivers/{driverDto.Id}");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        var tripState = await Factory.WithDbAsync(db =>
            db.Trips.AsNoTracking().SingleAsync(x => x.Id == trip.Id));
        Assert.Equal(TripStatus.Cancelled, tripState.Status);
        Assert.Equal(DeactivatedReason, tripState.CancelReason);

        Assert.Equal(HttpStatusCode.Unauthorized, (await driver.GetAsync("/api/me")).StatusCode);
    }

    // ------------------------------------------------------------ un solo viaje activo
    [Fact]
    public async Task Segundo_viaje_activo_del_mismo_pasajero_devuelve_409_y_tras_cancelar_puede_crear()
    {
        var (passenger, _) = await NewPassengerAsync();
        var first = await NewTripAsync(passenger);

        var duplicate = await passenger.PostAsJsonAsync("/api/trips", new
        {
            zone = "Puntarenas Centro",
            exactAddress = "Calle 2",
            paymentMethod = "Sinpe",
            hasPet = false
        });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        var activeCount = await Factory.WithDbAsync(db => db.Trips.CountAsync(
            t => t.PassengerId == first.PassengerId &&
                 (t.Status == TripStatus.Pending ||
                  t.Status == TripStatus.Accepted ||
                  t.Status == TripStatus.InProgress)));
        Assert.Equal(1, activeCount);

        (await passenger.PostAsJsonAsync($"/api/trips/{first.Id}/cancel", new { reason = "cambio de planes" }))
            .EnsureSuccessStatusCode();

        var second = await NewTripAsync(passenger);
        Assert.NotEqual(first.Id, second.Id);
    }

    [Fact]
    public async Task Dos_creaciones_simultaneas_del_mismo_pasajero_dejan_un_solo_viaje_activo()
    {
        var (passenger, auth) = await NewPassengerAsync();

        var body = new
        {
            zone = "Puntarenas Centro",
            exactAddress = "Calle 7, casa 3",
            paymentMethod = "Sinpe",
            hasPet = false
        };

        var responses = await Task.WhenAll(
            passenger.PostAsJsonAsync("/api/trips", body),
            passenger.PostAsJsonAsync("/api/trips", body));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);

        var stats = await Factory.WithDbAsync(async db =>
        {
            var total = await db.Trips.CountAsync(t => t.PassengerId == auth.User.Id);
            var active = await db.Trips.CountAsync(t =>
                t.PassengerId == auth.User.Id &&
                (t.Status == TripStatus.Pending ||
                 t.Status == TripStatus.Accepted ||
                 t.Status == TripStatus.InProgress));
            return (total, active);
        });

        Assert.Equal(1, stats.total);
        Assert.Equal(1, stats.active);
    }

    // ------------------------------------------------------------ cancelación segura
    [Fact]
    public async Task Cancelar_un_viaje_ya_cancelado_devuelve_409_sin_cambiar_el_motivo()
    {
        var (passenger, _) = await NewPassengerAsync();
        var trip = await NewTripAsync(passenger);

        (await passenger.PostAsJsonAsync($"/api/trips/{trip.Id}/cancel", new { reason = "primero" }))
            .EnsureSuccessStatusCode();

        var second = await passenger.PostAsJsonAsync($"/api/trips/{trip.Id}/cancel", new { reason = "segundo" });
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);

        var stored = await Factory.WithDbAsync(db =>
            db.Trips.AsNoTracking().SingleAsync(t => t.Id == trip.Id));
        Assert.Equal(TripStatus.Cancelled, stored.Status);
        Assert.Equal("primero", stored.CancelReason);
    }

    [Fact]
    public async Task Dos_cancelaciones_simultaneas_del_chofer_solo_confirman_una_y_lo_liberan_una_vez()
    {
        var (_, driver, driverDto, trip) = await NewAcceptedTripAsync(start: true);

        var responses = await Task.WhenAll(
            driver.PostAsJsonAsync($"/api/trips/{trip.Id}/cancel", new { reason = "avería 1" }),
            driver.PostAsJsonAsync($"/api/trips/{trip.Id}/cancel", new { reason = "avería 2" }));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);

        var state = await Factory.WithDbAsync(async db =>
        {
            var t = await db.Trips.AsNoTracking().SingleAsync(x => x.Id == trip.Id);
            var p = await db.DriverProfiles.AsNoTracking().SingleAsync(x => x.UserId == driverDto.Id);
            return (TripStatus: t.Status, t.CancelReason, ProfileStatus: p.Status);
        });
        Assert.Equal(TripStatus.Cancelled, state.TripStatus);
        Assert.Contains(state.CancelReason, new[] { "avería 1", "avería 2" });
        Assert.Equal(DriverStatus.Available, state.ProfileStatus);
    }

    [Fact]
    public async Task Pasajero_no_puede_cancelar_viaje_InProgress_y_tras_cancelar_el_chofer_puede_pedir_otro()
    {
        // Viaje en curso: el pasajero recibe 403 (semántica de permisos intacta).
        var (passenger, driver, driverDto, trip) = await NewAcceptedTripAsync(start: true);

        var forbidden = await passenger.PostAsJsonAsync(
            $"/api/trips/{trip.Id}/cancel", new { reason = "no quiero" });
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        // El chofer cancela correctamente y libera su estado.
        (await driver.PostAsJsonAsync($"/api/trips/{trip.Id}/cancel", new { reason = "fin" }))
            .EnsureSuccessStatusCode();

        var driverStatus = await Factory.WithDbAsync(db =>
            db.DriverProfiles.AsNoTracking().SingleAsync(d => d.UserId == driverDto.Id));
        Assert.Equal(DriverStatus.Available, driverStatus.Status);

        // El pasajero ya puede crear un viaje nuevo.
        var next = await NewTripAsync(passenger, "Calle 12, casa 4");
        Assert.Equal("Pending", next.Status);
    }

    [Fact]
    public async Task Desactivar_chofer_audita_solo_viajes_realmente_cancelados()
    {
        var (passenger1, _) = await NewPassengerAsync();
        var trip1 = await NewTripAsync(passenger1);
        var (passenger2, _) = await NewPassengerAsync();
        var trip2 = await NewTripAsync(passenger2);
        var (passenger3, _) = await NewPassengerAsync();
        var trip3 = await NewTripAsync(passenger3);

        var (driver, driverDto, _) = await NewDriverAsync();
        (await driver.PostAsync($"/api/trips/{trip1.Id}/accept", null)).EnsureSuccessStatusCode();

        var oldCancel = DateTime.UtcNow.AddHours(-1);
        await Factory.WithDbAsync(async db =>
        {
            var second = await db.Trips.SingleAsync(t => t.Id == trip2.Id);
            second.DriverId = driverDto.Id;
            second.Status = TripStatus.Accepted;
            second.AcceptedAtUtc = DateTime.UtcNow;

            var alreadyCancelled = await db.Trips.SingleAsync(t => t.Id == trip3.Id);
            alreadyCancelled.DriverId = driverDto.Id;
            alreadyCancelled.Status = TripStatus.Cancelled;
            alreadyCancelled.CancelledAtUtc = oldCancel;
            alreadyCancelled.CancelReason = "cancelado antes";
            await db.SaveChangesAsync();
        });

        var admin = await AdminClientAsync();
        var res = await admin.DeleteAsync($"/api/admin/drivers/{driverDto.Id}");
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);

        var state = await Factory.WithDbAsync(async db =>
        {
            var t1 = await db.Trips.AsNoTracking().SingleAsync(t => t.Id == trip1.Id);
            var t2 = await db.Trips.AsNoTracking().SingleAsync(t => t.Id == trip2.Id);
            var t3 = await db.Trips.AsNoTracking().SingleAsync(t => t.Id == trip3.Id);
            var cancelLogs = await db.AuditLogs.AsNoTracking()
                .Where(a => a.Action == "admin.trip_cancel" && a.Entity == "Trip")
                .Select(a => a.EntityId)
                .ToListAsync();
            var deactivateDetail = await db.AuditLogs.AsNoTracking()
                .Where(a => a.Action == "admin.driver_deactivate" && a.EntityId == driverDto.Id.ToString())
                .OrderByDescending(a => a.Id)
                .Select(a => a.Detail)
                .FirstAsync();
            return (t1, t2, t3, cancelLogs, deactivateDetail);
        });

        Assert.Equal(TripStatus.Cancelled, state.t1.Status);
        Assert.Equal(DeactivatedReason, state.t1.CancelReason);
        Assert.Equal(TripStatus.Cancelled, state.t2.Status);
        Assert.Equal(DeactivatedReason, state.t2.CancelReason);
        Assert.Equal("cancelado antes", state.t3.CancelReason);
        Assert.Equal(oldCancel, state.t3.CancelledAtUtc);

        Assert.Contains(trip1.Id.ToString(), state.cancelLogs);
        Assert.Contains(trip2.Id.ToString(), state.cancelLogs);
        Assert.DoesNotContain(trip3.Id.ToString(), state.cancelLogs);
        Assert.Contains(trip1.Id.ToString(), state.deactivateDetail ?? string.Empty);
        Assert.Contains(trip2.Id.ToString(), state.deactivateDetail ?? string.Empty);
        Assert.DoesNotContain(trip3.Id.ToString(), state.deactivateDetail ?? string.Empty);
    }

    [Fact]
    public async Task Chofer_no_aprobado_no_puede_iniciar_sesion_ni_usar_token()
    {
        var (driver, driverDto, email) = await NewDriverAsync();
        var admin = await AdminClientAsync();

        var res = await admin.PutAsJsonAsync($"/api/admin/drivers/{driverDto.Id}", new { isApproved = false });
        res.EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.Unauthorized, (await driver.GetAsync("/api/me")).StatusCode);

        var login = await Anon.PostAsJsonAsync("/api/auth/login", new
        {
            email,
            password = ApiFactory.DriverPassword
        });
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
    }
}
