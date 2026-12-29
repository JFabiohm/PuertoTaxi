using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using PuertoTaxi.Api.Contracts;
using Xunit;

namespace PuertoTaxi.Api.Tests;

/// <summary>
/// Resumen de ganancias del chofer (/api/trips/me/summary): suma únicamente
/// sus viajes completados, separa el total histórico del día local de Costa Rica
/// y no mezcla viajes de otros choferes ni viajes activos/cancelados.
/// </summary>
public class DriverEarningsTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private async Task<TripDto> CompleteTripAsync(
        HttpClient passenger, HttpClient driver, decimal? price)
    {
        var trip = await NewTripAsync(passenger);
        (await driver.PostAsync($"/api/trips/{trip.Id}/accept", null)).EnsureSuccessStatusCode();
        (await driver.PostAsync($"/api/trips/{trip.Id}/start", null)).EnsureSuccessStatusCode();
        var res = await driver.PostAsJsonAsync($"/api/trips/{trip.Id}/complete", new { price });
        res.EnsureSuccessStatusCode();
        return await ReadAsync<TripDto>(res);
    }

    private static async Task<DriverEarningsDto> GetSummaryAsync(HttpClient driver)
    {
        var res = await driver.GetAsync("/api/trips/me/summary");
        res.EnsureSuccessStatusCode();
        return await ReadAsync<DriverEarningsDto>(res);
    }

    [Fact]
    public async Task Chofer_suma_solo_sus_viajes_completados_con_precio()
    {
        var (passenger, _) = await NewPassengerAsync();
        var (driver, _, _) = await NewDriverAsync();

        await CompleteTripAsync(passenger, driver, 4500m);
        await CompleteTripAsync(passenger, driver, 2000m);

        // Viaje cancelado y viaje activo: no deben entrar al resumen.
        var cancelled = await NewTripAsync(passenger);
        (await passenger.PostAsJsonAsync($"/api/trips/{cancelled.Id}/cancel", new { reason = "prueba" }))
            .EnsureSuccessStatusCode();
        var pending = await NewTripAsync(passenger);
        (await driver.PostAsync($"/api/trips/{pending.Id}/accept", null)).EnsureSuccessStatusCode();

        // Viaje completado por otro chofer: tampoco debe sumarse.
        var (otherPassenger, _) = await NewPassengerAsync();
        var (otherDriver, _, _) = await NewDriverAsync();
        await CompleteTripAsync(otherPassenger, otherDriver, 9999m);

        var summary = await GetSummaryAsync(driver);

        Assert.Equal(2, summary.CompletedTrips);
        Assert.Equal(6500m, summary.TotalEarned);
        Assert.Equal(2, summary.CompletedThisMonth);
        Assert.Equal(6500m, summary.EarnedThisMonth);
        Assert.Equal(2, summary.CompletedToday);
        Assert.Equal(6500m, summary.EarnedToday);

        var otherSummary = await GetSummaryAsync(otherDriver);
        Assert.Equal(1, otherSummary.CompletedTrips);
        Assert.Equal(9999m, otherSummary.TotalEarned);
    }

    [Fact]
    public async Task Resumen_separa_el_total_historico_del_generado_hoy()
    {
        var (passenger, _) = await NewPassengerAsync();
        var (driver, _, _) = await NewDriverAsync();

        var oldTrip = await CompleteTripAsync(passenger, driver, 1000m);
        await CompleteTripAsync(passenger, driver, 3000m);

        // Mueve el primer viaje al día anterior (UTC-6): cuenta en el total, no en hoy.
        await Factory.WithDbAsync(async db =>
        {
            await db.Trips
                .Where(t => t.Id == oldTrip.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.CompletedAtUtc, DateTime.UtcNow.AddDays(-1)));
        });

        var summary = await GetSummaryAsync(driver);

        Assert.Equal(2, summary.CompletedTrips);
        Assert.Equal(4000m, summary.TotalEarned);
        Assert.Equal(1, summary.CompletedToday);
        Assert.Equal(3000m, summary.EarnedToday);
    }

    [Fact]
    public async Task Resumen_reinicia_el_contador_del_mes_al_cambiar_de_mes()
    {
        var (passenger, _) = await NewPassengerAsync();
        var (driver, _, _) = await NewDriverAsync();

        // Viaje del mes anterior: cuenta en el total histórico, no en "este mes".
        var oldTrip = await CompleteTripAsync(passenger, driver, 1000m);
        await CompleteTripAsync(passenger, driver, 3000m);

        await Factory.WithDbAsync(async db =>
        {
            await db.Trips
                .Where(t => t.Id == oldTrip.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.CompletedAtUtc, DateTime.UtcNow.AddMonths(-1)));
        });

        var summary = await GetSummaryAsync(driver);

        Assert.Equal(2, summary.CompletedTrips);
        Assert.Equal(4000m, summary.TotalEarned);
        Assert.Equal(1, summary.CompletedThisMonth);
        Assert.Equal(3000m, summary.EarnedThisMonth);
        Assert.Equal(1, summary.CompletedToday);
        Assert.Equal(3000m, summary.EarnedToday);
    }

    [Fact]
    public async Task Viaje_completado_sin_precio_cuenta_como_cero()
    {
        var (passenger, _) = await NewPassengerAsync();
        var (driver, _, _) = await NewDriverAsync();

        await CompleteTripAsync(passenger, driver, null);

        var summary = await GetSummaryAsync(driver);

        Assert.Equal(1, summary.CompletedTrips);
        Assert.Equal(0m, summary.TotalEarned);
        Assert.Equal(1, summary.CompletedThisMonth);
        Assert.Equal(0m, summary.EarnedThisMonth);
        Assert.Equal(1, summary.CompletedToday);
        Assert.Equal(0m, summary.EarnedToday);
    }

    [Fact]
    public async Task Pasajero_no_puede_ver_el_resumen_de_ganancias()
    {
        var (passenger, _) = await NewPassengerAsync();

        var res = await passenger.GetAsync("/api/trips/me/summary");

        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }
}
