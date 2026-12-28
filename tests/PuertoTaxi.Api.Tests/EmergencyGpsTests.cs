using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using PuertoTaxi.Api.Contracts;
using PuertoTaxi.Api.Domain;
using Xunit;

namespace PuertoTaxi.Api.Tests;

/// <summary>Pruebas del botón 10-33 con GPS real y asociación automática de viaje activo.</summary>
public class EmergencyGpsTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task Chofer_con_coordenadas_0_0_recibe_400_y_no_crea_alerta()
    {
        var (driver, driverDto, _) = await NewDriverAsync();

        var res = await driver.PostAsJsonAsync("/api/emergency", new
        {
            latitude = 0,
            longitude = 0,
            note = "Alerta activada desde el panel"
        });

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);

        var exists = await Factory.WithDbAsync(db =>
            db.EmergencyAlerts.AnyAsync(a => a.DriverId == driverDto.Id));
        Assert.False(exists);
    }

    [Fact]
    public async Task Chofer_con_coordenadas_validas_crea_alerta_sin_viaje_asociado()
    {
        var (driver, driverDto, _) = await NewDriverAsync();

        var res = await driver.PostAsJsonAsync("/api/emergency", new
        {
            latitude = 9.976m,
            longitude = -84.838m,
            note = "Alerta activada desde el panel"
        });

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var alert = await ReadAsync<EmergencyDto>(res);

        Assert.Equal(driverDto.Id, alert.DriverId);
        Assert.Equal(9.976m, alert.Latitude);
        Assert.Equal(-84.838m, alert.Longitude);
        Assert.Null(alert.TripId);
        Assert.True(alert.IsActive);

        var persisted = await Factory.WithDbAsync(db =>
            db.EmergencyAlerts.AsNoTracking().SingleAsync(a => a.Id == alert.Id));
        Assert.Equal(9.976m, persisted.Latitude);
        Assert.Equal(-84.838m, persisted.Longitude);
        Assert.Null(persisted.TripId);
    }

    [Fact]
    public async Task Chofer_con_viaje_activo_asocia_la_alerta_automaticamente()
    {
        var (passenger, _) = await NewPassengerAsync();
        var trip = await NewTripAsync(passenger);
        var (driver, driverDto, _) = await NewDriverAsync();

        (await driver.PostAsync($"/api/trips/{trip.Id}/accept", null)).EnsureSuccessStatusCode();

        var res = await driver.PostAsJsonAsync("/api/emergency", new
        {
            latitude = 9.976m,
            longitude = -84.838m
        });

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var alert = await ReadAsync<EmergencyDto>(res);

        Assert.Equal(driverDto.Id, alert.DriverId);
        Assert.Equal(trip.Id, alert.TripId);

        var persisted = await Factory.WithDbAsync(db =>
            db.EmergencyAlerts.AsNoTracking().SingleAsync(a => a.Id == alert.Id));
        Assert.Equal(trip.Id, persisted.TripId);
    }

    [Fact]
    public async Task Chofer_no_puede_asociar_un_viaje_de_otro_chofer()
    {
        var (passenger, _) = await NewPassengerAsync();
        var trip = await NewTripAsync(passenger);
        var (driverA, _, _) = await NewDriverAsync();
        var (driverB, driverDtoB, _) = await NewDriverAsync();

        (await driverA.PostAsync($"/api/trips/{trip.Id}/accept", null)).EnsureSuccessStatusCode();

        var res = await driverB.PostAsJsonAsync("/api/emergency", new
        {
            latitude = 9.976m,
            longitude = -84.838m,
            tripId = trip.Id
        });

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);

        // El intento rechazado no debe crear ninguna alerta para ese chofer.
        var count = await Factory.WithDbAsync(db =>
            db.EmergencyAlerts.CountAsync(a => a.DriverId == driverDtoB.Id));
        Assert.Equal(0, count);
    }

    [Fact]
    public async Task Chofer_con_coordenadas_0_0_y_viaje_activo_recibe_400_y_no_crea_alerta()
    {
        var (passenger, _) = await NewPassengerAsync();
        var trip = await NewTripAsync(passenger);
        var (driver, driverDto, _) = await NewDriverAsync();

        (await driver.PostAsync($"/api/trips/{trip.Id}/accept", null)).EnsureSuccessStatusCode();

        var res = await driver.PostAsJsonAsync("/api/emergency", new
        {
            latitude = 0,
            longitude = 0,
            note = "Alerta activada desde el panel"
        });

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);

        // El validador rechaza antes de auto-asociar el viaje activo.
        var exists = await Factory.WithDbAsync(db =>
            db.EmergencyAlerts.AnyAsync(a => a.DriverId == driverDto.Id));
        Assert.False(exists);
    }

    [Fact]
    public async Task Chofer_puede_asociar_explicitamente_su_viaje_activo()
    {
        var (passenger, _) = await NewPassengerAsync();
        var trip = await NewTripAsync(passenger);
        var (driver, driverDto, _) = await NewDriverAsync();

        (await driver.PostAsync($"/api/trips/{trip.Id}/accept", null)).EnsureSuccessStatusCode();
        (await driver.PostAsync($"/api/trips/{trip.Id}/start", null)).EnsureSuccessStatusCode();

        var res = await driver.PostAsJsonAsync("/api/emergency", new
        {
            latitude = 9.977m,
            longitude = -84.839m,
            tripId = trip.Id
        });

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var alert = await ReadAsync<EmergencyDto>(res);
        Assert.Equal(driverDto.Id, alert.DriverId);
        Assert.Equal(trip.Id, alert.TripId);

        var persisted = await Factory.WithDbAsync(db =>
            db.EmergencyAlerts.AsNoTracking().SingleAsync(a => a.Id == alert.Id));
        Assert.Equal(trip.Id, persisted.TripId);
    }

    [Fact]
    public async Task Segunda_activacion_actualiza_la_alerta_activa_sin_crear_otra()
    {
        var (passenger, _) = await NewPassengerAsync();
        var trip = await NewTripAsync(passenger);
        var (driver, driverDto, _) = await NewDriverAsync();

        // Primera activación sin viaje activo todavía.
        var firstRes = await driver.PostAsJsonAsync("/api/emergency", new
        {
            latitude = 9.976m,
            longitude = -84.838m,
            note = "Primera alerta"
        });
        firstRes.EnsureSuccessStatusCode();
        var first = await ReadAsync<EmergencyDto>(firstRes);
        Assert.Null(first.TripId);

        // Luego acepta un viaje y vuelve a activar el 10-33 con otra ubicación.
        (await driver.PostAsync($"/api/trips/{trip.Id}/accept", null)).EnsureSuccessStatusCode();

        var secondRes = await driver.PostAsJsonAsync("/api/emergency", new
        {
            latitude = 10.001m,
            longitude = -84.900m,
            note = "Segunda alerta"
        });
        secondRes.EnsureSuccessStatusCode();
        var second = await ReadAsync<EmergencyDto>(secondRes);

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(10.001m, second.Latitude);
        Assert.Equal(-84.900m, second.Longitude);
        Assert.Equal(trip.Id, second.TripId);
        Assert.True(second.IsActive);

        var snapshot = await Factory.WithDbAsync(async db =>
        {
            var alerts = await db.EmergencyAlerts.AsNoTracking()
                .Where(a => a.DriverId == driverDto.Id)
                .ToListAsync();
            return alerts;
        });

        var persisted = Assert.Single(snapshot);
        Assert.Equal(first.Id, persisted.Id);
        Assert.True(persisted.IsActive);
        Assert.Equal(10.001m, persisted.Latitude);
        Assert.Equal(-84.900m, persisted.Longitude);
        Assert.Equal(trip.Id, persisted.TripId);
        Assert.Equal("Segunda alerta", persisted.Note);
        Assert.Single(snapshot, a => a.IsActive);
    }

    [Fact]
    public async Task Dos_activaciones_concurrentes_del_mismo_chofer_devuelven_la_misma_alerta_activa()
    {
        var (driverA, driverDto, email) = await NewDriverAsync();
        var authB = await LoginAsync(email, ApiFactory.DriverPassword);
        var driverB = WithToken(authB.AccessToken);

        var responses = await Task.WhenAll(
            driverA.PostAsJsonAsync("/api/emergency", new
            {
                latitude = 9.976m,
                longitude = -84.838m,
                note = "Alerta concurrente A"
            }),
            driverB.PostAsJsonAsync("/api/emergency", new
            {
                latitude = 10.010m,
                longitude = -84.900m,
                note = "Alerta concurrente B"
            }));

        Assert.All(responses, res => Assert.Equal(HttpStatusCode.OK, res.StatusCode));
        var first = await ReadAsync<EmergencyDto>(responses[0]);
        var second = await ReadAsync<EmergencyDto>(responses[1]);
        Assert.Equal(first.Id, second.Id);

        var alerts = await Factory.WithDbAsync(db =>
            db.EmergencyAlerts.AsNoTracking()
                .Where(a => a.DriverId == driverDto.Id)
                .ToListAsync());

        var persisted = Assert.Single(alerts);
        Assert.True(persisted.IsActive);
        Assert.Equal(first.Id, persisted.Id);
        Assert.Contains(
            (persisted.Latitude, persisted.Longitude),
            new[] { (9.976m, -84.838m), (10.010m, -84.900m) });
    }

    [Fact]
    public async Task Con_dos_viajes_activos_asocia_el_mas_reciente()
    {
        // Un pasajero solo puede tener un viaje activo (índice único filtrado),
        // así que los dos viajes activos del chofer vienen de pasajeros distintos.
        var (passengerA, _) = await NewPassengerAsync();
        var (passengerB, _) = await NewPassengerAsync();
        var olderTrip = await NewTripAsync(passengerA, "Calle A, casa 1");
        var newerTrip = await NewTripAsync(passengerB, "Calle B, casa 2");
        var (driver, driverDto, _) = await NewDriverAsync();

        var now = DateTime.UtcNow;
        await Factory.WithDbAsync(async db =>
        {
            var older = await db.Trips.SingleAsync(t => t.Id == olderTrip.Id);
            older.DriverId = driverDto.Id;
            older.Status = TripStatus.Accepted;
            older.CreatedAtUtc = now.AddMinutes(-15);
            older.AcceptedAtUtc = now.AddMinutes(-10);

            var newer = await db.Trips.SingleAsync(t => t.Id == newerTrip.Id);
            newer.DriverId = driverDto.Id;
            newer.Status = TripStatus.InProgress;
            newer.CreatedAtUtc = now.AddMinutes(-3);
            newer.AcceptedAtUtc = now.AddMinutes(-2);

            await db.SaveChangesAsync();
        });

        var res = await driver.PostAsJsonAsync("/api/emergency", new
        {
            latitude = 9.976m,
            longitude = -84.838m
        });

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var alert = await ReadAsync<EmergencyDto>(res);
        Assert.Equal(newerTrip.Id, alert.TripId);
    }

    [Fact]
    public async Task Resolver_y_volver_a_activar_deja_alerta_activa_coherente()
    {
        var (driver, driverDto, _) = await NewDriverAsync();
        var admin = await AdminClientAsync();

        var firstRes = await driver.PostAsJsonAsync("/api/emergency", new
        {
            latitude = 9.976m,
            longitude = -84.838m,
            note = "Primer aviso"
        });
        firstRes.EnsureSuccessStatusCode();
        var first = await ReadAsync<EmergencyDto>(firstRes);

        var resolved = await admin.PostAsJsonAsync(
            $"/api/emergency/{first.Id}/resolve", new { note = "Atendida" });
        Assert.Equal(HttpStatusCode.NoContent, resolved.StatusCode);

        var secondRes = await driver.PostAsJsonAsync("/api/emergency", new
        {
            latitude = 10.001m,
            longitude = -84.900m,
            note = "Reactivación"
        });
        secondRes.EnsureSuccessStatusCode();
        var second = await ReadAsync<EmergencyDto>(secondRes);

        Assert.True(second.IsActive);
        Assert.Null(second.ResolvedAtUtc);
        Assert.Null(second.ResolutionNote);

        var active = await admin.GetFromJsonAsync<List<EmergencyDto>>("/api/emergency/active");
        Assert.Contains(active!, a => a.Id == second.Id && a.IsActive);
        Assert.DoesNotContain(active!, a => a.Id == first.Id);

        var persisted = await Factory.WithDbAsync(db =>
            db.EmergencyAlerts.AsNoTracking().Where(a => a.DriverId == driverDto.Id).ToListAsync());
        Assert.Single(persisted, a => a.IsActive);
        var old = Assert.Single(persisted, a => a.Id == first.Id);
        Assert.False(old.IsActive);
        Assert.Equal("Atendida", old.ResolutionNote);
    }
}
