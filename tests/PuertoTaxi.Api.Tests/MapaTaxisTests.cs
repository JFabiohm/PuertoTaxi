using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using PuertoTaxi.Api.Contracts;
using Xunit;

namespace PuertoTaxi.Api.Tests;

/// <summary>
/// Mapa en vivo: el pasajero ve la posición del chofer solo con el viaje en curso
/// y el admin recibe la última ubicación de cada chofer en su lista.
/// </summary>
public class MapaTaxisTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private static Task<HttpResponseMessage> ReportLocationAsync(HttpClient driver, decimal lat, decimal lng) =>
        driver.PatchAsJsonAsync("/api/drivers/me/location", new { latitude = lat, longitude = lng });

    [Fact]
    public async Task Aceptar_sin_GPS_previo_no_expone_posicion_ni_marca()
    {
        var (passenger, _) = await NewPassengerAsync();
        var trip = await NewTripAsync(passenger);
        var (driver, _, _) = await NewDriverAsync();

        var accept = await driver.PostAsync($"/api/trips/{trip.Id}/accept", null);
        accept.EnsureSuccessStatusCode();

        var accepted = await ReadAsync<TripDto>(await passenger.GetAsync($"/api/trips/{trip.Id}"));
        Assert.Null(accepted.DriverLatitude);
        Assert.Null(accepted.DriverLocationUpdatedUtc);
    }

    [Fact]
    public async Task Pasajero_ve_la_posicion_del_chofer_solo_mientras_el_viaje_esta_en_curso()
    {
        var (passenger, _) = await NewPassengerAsync();
        var trip = await NewTripAsync(passenger);
        var (driver, driverDto, _) = await NewDriverAsync();

        // Antes de aceptar no se expone la posición del chofer.
        var location = await ReportLocationAsync(driver, 9.9771m, -84.8390m);
        Assert.Equal(HttpStatusCode.NoContent, location.StatusCode);

        var pending = await ReadAsync<TripDto>(await passenger.GetAsync($"/api/trips/{trip.Id}"));
        Assert.Null(pending.DriverLatitude);
        Assert.Null(pending.DriverLongitude);
        Assert.Null(pending.DriverLocationUpdatedUtc);

        // Simula que el GPS recibido quedó antiguo antes de aceptar el viaje.
        var gpsTimestamp = DateTime.UtcNow.AddHours(-3);
        await Factory.WithDbAsync(async db =>
        {
            var profile = await db.DriverProfiles.SingleAsync(d => d.UserId == driverDto.Id);
            profile.LastLocationUtc = gpsTimestamp;
            await db.SaveChangesAsync();
        });

        // Aceptar no debe hacer que una ubicación antigua parezca reciente.
        var accept = await driver.PostAsync($"/api/trips/{trip.Id}/accept", null);
        accept.EnsureSuccessStatusCode();

        var accepted = await ReadAsync<TripDto>(await passenger.GetAsync($"/api/trips/{trip.Id}"));
        Assert.Equal(9.9771m, accepted.DriverLatitude);
        Assert.Equal(-84.8390m, accepted.DriverLongitude);
        Assert.Equal(gpsTimestamp, accepted.DriverLocationUpdatedUtc);

        // Cuando el chofer se mueve, la lista del pasajero refleja la nueva posición.
        await ReportLocationAsync(driver, 9.9800m, -84.8350m);
        var mine = await passenger.GetFromJsonAsync<List<TripDto>>("/api/trips/me");
        var listed = mine!.Single(t => t.Id == trip.Id);
        Assert.Equal(9.9800m, listed.DriverLatitude);
        Assert.Equal(-84.8350m, listed.DriverLongitude);
    }

    [Fact]
    public async Task Marca_de_ubicacion_del_chofer_sale_en_UTC_con_sufijo_Z()
    {
        var (passenger, _) = await NewPassengerAsync();
        var trip = await NewTripAsync(passenger);
        var (driver, _, _) = await NewDriverAsync();

        await ReportLocationAsync(driver, 9.9771m, -84.8390m);
        (await driver.PostAsync($"/api/trips/{trip.Id}/accept", null)).EnsureSuccessStatusCode();

        // Se verifica el JSON crudo: el navegador necesita la 'Z' para no interpretar la hora como local.
        var json = await (await passenger.GetAsync($"/api/trips/{trip.Id}")).Content.ReadAsStringAsync();
        var match = System.Text.RegularExpressions.Regex.Match(json, "\"driverLocationUpdatedUtc\":\"([^\"]+)\"");
        Assert.True(match.Success);
        Assert.EndsWith("Z", match.Groups[1].Value);
    }

    [Fact]
    public async Task Fechas_del_viaje_se_serializan_en_UTC_con_sufijo_Z()
    {
        var (passenger, _) = await NewPassengerAsync();
        var trip = await NewTripAsync(passenger);

        var json = await (await passenger.GetAsync($"/api/trips/{trip.Id}")).Content.ReadAsStringAsync();
        var match = System.Text.RegularExpressions.Regex.Match(json, "\"createdAtUtc\":\"([^\"]+)\"");
        Assert.True(match.Success);
        Assert.EndsWith("Z", match.Groups[1].Value);
    }

    [Fact]
    public async Task Posicion_del_chofer_se_oculta_al_completar_el_viaje()
    {
        var (passenger, _) = await NewPassengerAsync();
        var trip = await NewTripAsync(passenger);
        var (driver, _, _) = await NewDriverAsync();

        await ReportLocationAsync(driver, 9.9771m, -84.8390m);
        (await driver.PostAsync($"/api/trips/{trip.Id}/accept", null)).EnsureSuccessStatusCode();
        (await driver.PostAsync($"/api/trips/{trip.Id}/start", null)).EnsureSuccessStatusCode();

        var inProgress = await ReadAsync<TripDto>(await passenger.GetAsync($"/api/trips/{trip.Id}"));
        Assert.Equal(9.9771m, inProgress.DriverLatitude);

        var complete = await driver.PostAsJsonAsync($"/api/trips/{trip.Id}/complete", new { price = 1500m });
        complete.EnsureSuccessStatusCode();

        var completed = await ReadAsync<TripDto>(await passenger.GetAsync($"/api/trips/{trip.Id}"));
        Assert.Null(completed.DriverLatitude);
        Assert.Null(completed.DriverLongitude);
        Assert.Null(completed.DriverLocationUpdatedUtc);
    }

    [Fact]
    public async Task Ubicacion_del_chofer_fuera_de_rango_o_centinela_0_0_es_rechazada()
    {
        var (driver, driverDto, _) = await NewDriverAsync();
        await ReportLocationAsync(driver, 9.9650m, -84.8200m);

        var sentinel = await ReportLocationAsync(driver, 0m, 0m);
        Assert.Equal(HttpStatusCode.BadRequest, sentinel.StatusCode);

        var outOfRange = await ReportLocationAsync(driver, 90.000001m, -84.8m);
        Assert.Equal(HttpStatusCode.BadRequest, outOfRange.StatusCode);

        // La última posición válida no se pisa con los valores rechazados.
        var admin = await AdminClientAsync();
        var drivers = await ReadAsync<List<AdminDriverDto>>(await admin.GetAsync("/api/admin/drivers"));
        var listed = drivers.Single(d => d.Id == driverDto.Id);
        Assert.Equal(9.9650m, listed.LastLat);
        Assert.Equal(-84.8200m, listed.LastLng);
    }

    [Fact]
    public async Task Admin_recibe_la_ultima_ubicacion_de_cada_chofer()
    {
        var (driver, driverDto, _) = await NewDriverAsync();
        var reported = await ReportLocationAsync(driver, 9.9650m, -84.8200m);
        Assert.Equal(HttpStatusCode.NoContent, reported.StatusCode);

        var admin = await AdminClientAsync();
        var drivers = await ReadAsync<List<AdminDriverDto>>(await admin.GetAsync("/api/admin/drivers"));
        var listed = drivers.Single(d => d.Id == driverDto.Id);

        Assert.Equal(9.9650m, listed.LastLat);
        Assert.Equal(-84.8200m, listed.LastLng);
        Assert.NotNull(listed.LastSeenUtc);
    }

    [Fact]
    public async Task Chofer_no_ve_ubicacion_de_otros_choferes_pero_admin_si()
    {
        var (driverA, driverDto, _) = await NewDriverAsync();
        var (driverB, _, _) = await NewDriverAsync();
        await ReportLocationAsync(driverA, 9.9650m, -84.8200m);

        var fleetResponse = await driverB.GetAsync("/api/drivers");
        Assert.Equal(HttpStatusCode.Forbidden, fleetResponse.StatusCode);

        var detailResponse = await driverB.GetAsync($"/api/drivers/{driverDto.Id}");
        Assert.Equal(HttpStatusCode.Forbidden, detailResponse.StatusCode);

        var admin = await AdminClientAsync();
        var adminFleetResponse = await admin.GetAsync("/api/drivers");
        adminFleetResponse.EnsureSuccessStatusCode();
        var fleetJson = await adminFleetResponse.Content.ReadAsStringAsync();
        Assert.Contains(driverDto.Id.ToString(), fleetJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("lastLat", fleetJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("lastLng", fleetJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("lastSeenUtc", fleetJson, StringComparison.OrdinalIgnoreCase);

        var adminDetailResponse = await admin.GetAsync($"/api/drivers/{driverDto.Id}");
        adminDetailResponse.EnsureSuccessStatusCode();
        var detailJson = await adminDetailResponse.Content.ReadAsStringAsync();
        Assert.DoesNotContain("lastLat", detailJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("lastLng", detailJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("lastSeenUtc", detailJson, StringComparison.OrdinalIgnoreCase);

        var adminDrivers = await ReadAsync<List<AdminDriverDto>>(await admin.GetAsync("/api/admin/drivers"));
        var driverAInAdmin = adminDrivers.Single(d => d.Id == driverDto.Id);
        Assert.Equal(9.9650m, driverAInAdmin.LastLat);
        Assert.Equal(-84.8200m, driverAInAdmin.LastLng);
        Assert.NotNull(driverAInAdmin.LastSeenUtc);
    }
}
