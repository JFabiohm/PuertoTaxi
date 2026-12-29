using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using PuertoTaxi.Api.Contracts;
using PuertoTaxi.Api.Domain;
using Xunit;

namespace PuertoTaxi.Api.Tests;

/// <summary>
/// Casos límite adicionales de concurrencia, aislamiento entre choferes y transiciones de estado.
/// No duplican los escenarios de TripsTests.cs (que solo cubre aceptación secuencial y cancelación en Pending).
/// </summary>
public class EdgeCasesAdicionalesTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task Dos_choferes_aceptan_el_mismo_viaje_en_paralelo_y_solo_uno_gana()
    {
        var (passenger, _) = await NewPassengerAsync();
        var trip = await NewTripAsync(passenger);

        var (driverA, driverDtoA, _) = await NewDriverAsync();
        var (driverB, driverDtoB, _) = await NewDriverAsync();

        // Ambos choferes intentan reclamar el mismo viaje al mismo tiempo.
        var responses = await Task.WhenAll(
            driverA.PostAsync($"/api/trips/{trip.Id}/accept", null),
            driverB.PostAsync($"/api/trips/{trip.Id}/accept", null));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);

        var winnerId = responses[0].StatusCode == HttpStatusCode.OK ? driverDtoA.Id : driverDtoB.Id;
        var loserId = responses[0].StatusCode == HttpStatusCode.OK ? driverDtoB.Id : driverDtoA.Id;

        // En BD el viaje queda con un único ganador y el chofer perdedor NO queda ocupado (OnTrip).
        var snapshot = await Factory.WithDbAsync(async db =>
        {
            var t = await db.Trips.AsNoTracking().SingleAsync(x => x.Id == trip.Id);
            var profiles = await db.DriverProfiles.AsNoTracking()
                .Where(p => p.UserId == driverDtoA.Id || p.UserId == driverDtoB.Id)
                .ToDictionaryAsync(p => p.UserId, p => p.Status);
            return (t.Status, t.DriverId, WinnerStatus: profiles[winnerId], LoserStatus: profiles[loserId]);
        });

        Assert.Equal(TripStatus.Accepted, snapshot.Status);
        Assert.Equal(winnerId, snapshot.DriverId);
        Assert.Equal(DriverStatus.OnTrip, snapshot.WinnerStatus);
        Assert.Equal(DriverStatus.Available, snapshot.LoserStatus);
    }

    [Fact]
    public async Task Un_chofer_no_puede_iniciar_completar_ni_cancelar_el_viaje_de_otro()
    {
        var (passenger, _) = await NewPassengerAsync();
        var trip = await NewTripAsync(passenger);

        var (driverA, driverDtoA, _) = await NewDriverAsync();
        var (driverB, driverDtoB, _) = await NewDriverAsync();

        (await driverA.PostAsync($"/api/trips/{trip.Id}/accept", null)).EnsureSuccessStatusCode();

        // Chofer B intenta operar un viaje aceptado por el chofer A (escalada horizontal / IDOR).
        Assert.Equal(HttpStatusCode.Conflict,
            (await driverB.PostAsync($"/api/trips/{trip.Id}/start", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await driverB.PostAsJsonAsync($"/api/trips/{trip.Id}/cancel", new { reason = "intruso" })).StatusCode);

        // El dueño sí puede iniciarlo, pero el intruso tampoco puede completarlo ni cobrarlo.
        (await driverA.PostAsync($"/api/trips/{trip.Id}/start", null)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict,
            (await driverB.PostAsJsonAsync($"/api/trips/{trip.Id}/complete", new { price = 100m })).StatusCode);

        var snapshot = await Factory.WithDbAsync(async db =>
        {
            var t = await db.Trips.AsNoTracking().SingleAsync(x => x.Id == trip.Id);
            var intruderStatus = await db.DriverProfiles.AsNoTracking()
                .Where(p => p.UserId == driverDtoB.Id)
                .Select(p => p.Status)
                .SingleAsync();
            return (t.Status, t.DriverId, t.Price, t.CancelledAtUtc, t.CancelReason, IntruderStatus: intruderStatus);
        });

        Assert.Equal(TripStatus.InProgress, snapshot.Status);
        Assert.Equal(driverDtoA.Id, snapshot.DriverId);
        Assert.Null(snapshot.Price);
        Assert.Null(snapshot.CancelledAtUtc);
        Assert.Null(snapshot.CancelReason);
        Assert.Equal(DriverStatus.Available, snapshot.IntruderStatus);
    }

    [Fact]
    public async Task Pasajero_no_puede_cancelar_un_viaje_ya_iniciado()
    {
        var (passenger, _) = await NewPassengerAsync();
        var trip = await NewTripAsync(passenger);

        var (driver, driverDto, _) = await NewDriverAsync();
        (await driver.PostAsync($"/api/trips/{trip.Id}/accept", null)).EnsureSuccessStatusCode();
        (await driver.PostAsync($"/api/trips/{trip.Id}/start", null)).EnsureSuccessStatusCode();

        // Una vez en curso (InProgress), el pasajero ya no puede cancelar unilateralmente.
        var cancelByPassenger = await passenger.PostAsJsonAsync(
            $"/api/trips/{trip.Id}/cancel", new { reason = "ya no quiero" });
        Assert.Equal(HttpStatusCode.Forbidden, cancelByPassenger.StatusCode);

        var stillRunning = await passenger.GetFromJsonAsync<TripDto>($"/api/trips/{trip.Id}", JsonOpts);
        Assert.Equal("InProgress", stillRunning!.Status);

        // El chofer sí puede cancelar por causa operativa y queda libre (Available) otra vez.
        var cancelByDriver = await driver.PostAsJsonAsync(
            $"/api/trips/{trip.Id}/cancel", new { reason = "avería del vehículo" });
        cancelByDriver.EnsureSuccessStatusCode();

        var cancelled = await ReadAsync<TripDto>(cancelByDriver);
        Assert.Equal("Cancelled", cancelled.Status);
        Assert.Equal("avería del vehículo", cancelled.CancelReason);

        var admin = await AdminClientAsync();
        var fleet = await admin.GetFromJsonAsync<List<AdminDriverDto>>("/api/admin/drivers", JsonOpts);
        Assert.Equal("Available", fleet!.Single(d => d.Id == driverDto.Id).Status.ToString());
    }
}
