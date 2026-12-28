using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using PuertoTaxi.Api.Contracts;
using PuertoTaxi.Api.Domain;
using Xunit;

namespace PuertoTaxi.Api.Tests;

/// <summary>
/// Lote 6: catálogo canónico de UnitType, validación de CurrentZone y
/// compatibilidad viaje/chofer según preferencias (mascota, SINPE y unidad).
/// </summary>
public class TripCompatibilityTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private static Task<HttpResponseMessage> PostTripAsync(
        HttpClient passenger,
        string paymentMethod = "Cash",
        bool hasPet = false,
        string? unitType = null) =>
        passenger.PostAsJsonAsync("/api/trips", new
        {
            zone = "Puntarenas Centro",
            exactAddress = "Calle 1, casa 2",
            paymentMethod,
            hasPet,
            unitType
        });

    private static async Task<TripDto> CreateTripAsync(
        HttpClient passenger,
        string paymentMethod = "Cash",
        bool hasPet = false,
        string? unitType = null)
    {
        var res = await PostTripAsync(passenger, paymentMethod, hasPet, unitType);
        res.EnsureSuccessStatusCode();
        return await ReadAsync<TripDto>(res);
    }

    // ------------------------------------------------------------ catálogo UnitType
    [Theory]
    [InlineData("CUALQUIERA")]
    [InlineData("SEDAN")]
    [InlineData("RURAL")]
    [InlineData("DISCAPACIDAD")]
    [InlineData("VAN")]
    public async Task Viaje_acepta_valores_del_catalogo_canonico(string unitType)
    {
        var (passenger, _) = await NewPassengerAsync();
        var res = await PostTripAsync(passenger, unitType: unitType);

        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var trip = await ReadAsync<TripDto>(res);
        Assert.Equal(unitType, trip.UnitType);
    }

    [Theory]
    [InlineData("FERRARI")]
    [InlineData("BICI")]
    [InlineData("SEDAN PLUS")]
    public async Task Viaje_rechaza_tipos_de_unidad_fuera_del_catalogo(string unitType)
    {
        var (passenger, _) = await NewPassengerAsync();
        var res = await PostTripAsync(passenger, unitType: unitType);

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Viaje_normaliza_alias_SEDAN_con_tilde_a_SEDAN()
    {
        var (passenger, _) = await NewPassengerAsync();
        var trip = await CreateTripAsync(passenger, unitType: "SEDÁN");

        Assert.Equal("SEDAN", trip.UnitType);

        var stored = await Factory.WithDbAsync(db =>
            db.Trips.AsNoTracking().SingleAsync(t => t.Id == trip.Id));
        Assert.Equal("SEDAN", stored.UnitType);
    }

    [Fact]
    public async Task Alta_de_chofer_acepta_alias_y_rechaza_unidad_invalida()
    {
        var admin = await AdminClientAsync();
        var suffix = NewSuffix();

        var alias = await admin.PostAsJsonAsync("/api/admin/drivers", new
        {
            fullName = "Chofer Alias",
            phone = NewPhone(),
            email = $"alias{suffix}@test.local",
            password = ApiFactory.DriverPassword,
            licensePlate = "A" + suffix[..6].ToUpperInvariant(),
            unitType = "Sedán",
            currentZone = "Puntarenas Centro"
        });
        Assert.Equal(HttpStatusCode.Created, alias.StatusCode);
        var created = await ReadAsync<AdminDriverDto>(alias);
        Assert.Equal("SEDAN", created.UnitType);

        var invalid = await admin.PostAsJsonAsync("/api/admin/drivers", new
        {
            fullName = "Chofer Bici",
            phone = NewPhone(),
            email = $"bici{suffix}@test.local",
            password = ApiFactory.DriverPassword,
            licensePlate = "B" + suffix[..6].ToUpperInvariant(),
            unitType = "BICI",
            currentZone = "Puntarenas Centro"
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Fact]
    public async Task Preferencias_y_edicion_de_chofer_validan_y_normalizan_UnitType()
    {
        var (driverClient, driver, _) = await NewDriverAsync(unitType: "SEDÁN");
        Assert.Equal("SEDAN", driver.UnitType);

        var prefsAlias = await driverClient.PatchAsJsonAsync("/api/drivers/me/preferences", new
        {
            unitType = "SEDÁN"
        });
        Assert.Equal(HttpStatusCode.OK, prefsAlias.StatusCode);
        var prefDriver = await ReadAsync<DriverDto>(prefsAlias);
        Assert.Equal("SEDAN", prefDriver.UnitType);

        var prefsInvalid = await driverClient.PatchAsJsonAsync("/api/drivers/me/preferences", new
        {
            unitType = "BICI"
        });
        Assert.Equal(HttpStatusCode.BadRequest, prefsInvalid.StatusCode);

        var admin = await AdminClientAsync();
        var updateValid = await admin.PutAsJsonAsync($"/api/admin/drivers/{driver.Id}", new
        {
            unitType = "SEDÁN"
        });
        Assert.Equal(HttpStatusCode.OK, updateValid.StatusCode);
        Assert.Equal("SEDAN", (await ReadAsync<AdminDriverDto>(updateValid)).UnitType);

        var updateInvalid = await admin.PutAsJsonAsync($"/api/admin/drivers/{driver.Id}", new
        {
            unitType = "BICI"
        });
        Assert.Equal(HttpStatusCode.BadRequest, updateInvalid.StatusCode);
    }

    // ------------------------------------------------------------ CurrentZone
    [Theory]
    [InlineData("   ")]
    [InlineData("Centro\u0007")]
    public async Task CurrentZone_invalida_es_rechazada_al_crear_chofer(string zone)
    {
        var admin = await AdminClientAsync();
        var suffix = NewSuffix();

        var res = await admin.PostAsJsonAsync("/api/admin/drivers", new
        {
            fullName = "Chofer Zona",
            phone = NewPhone(),
            email = $"zona{suffix}@test.local",
            password = ApiFactory.DriverPassword,
            licensePlate = "Z" + suffix[..6].ToUpperInvariant(),
            unitType = "SEDAN",
            currentZone = zone
        });

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task CurrentZone_invalida_es_rechazada_en_preferencias_y_edicion_pero_zona_libre_valida_se_acepta()
    {
        var (driverClient, driver, _) = await NewDriverAsync();
        var admin = await AdminClientAsync();

        foreach (var zone in new[] { "   ", "Centro\u0007", new string('Z', 61) })
        {
            var pref = await driverClient.PatchAsJsonAsync("/api/drivers/me/preferences", new
            {
                currentZone = zone
            });
            Assert.Equal(HttpStatusCode.BadRequest, pref.StatusCode);

            var edit = await admin.PutAsJsonAsync($"/api/admin/drivers/{driver.Id}", new
            {
                currentZone = zone
            });
            Assert.Equal(HttpStatusCode.BadRequest, edit.StatusCode);
        }

        // No se impone todavía lista blanca de zonas: un texto libre válido se acepta.
        var custom = await driverClient.PatchAsJsonAsync("/api/drivers/me/preferences", new
        {
            currentZone = "Zona Personalizada"
        });
        Assert.Equal(HttpStatusCode.OK, custom.StatusCode);
        Assert.Equal("Zona Personalizada", (await ReadAsync<DriverDto>(custom)).CurrentZone);
    }

    // ------------------------------------------------------------ compatibilidad Available / Accept
    [Fact]
    public async Task Available_y_Accept_excluyen_viaje_con_mascota_si_el_chofer_no_acepta_mascotas()
    {
        var (passenger, _) = await NewPassengerAsync();
        var trip = await CreateTripAsync(passenger, paymentMethod: "Cash", hasPet: true);
        var (driver, driverDto, _) = await NewDriverAsync(acceptsSinpe: true, acceptsPets: false);

        var available = await driver.GetFromJsonAsync<List<TripDto>>("/api/trips/available");
        Assert.DoesNotContain(available!, t => t.Id == trip.Id);

        var accept = await driver.PostAsync($"/api/trips/{trip.Id}/accept", null);
        Assert.Equal(HttpStatusCode.Conflict, accept.StatusCode);

        var state = await Factory.WithDbAsync(async db =>
        {
            var storedTrip = await db.Trips.AsNoTracking().SingleAsync(t => t.Id == trip.Id);
            var profile = await db.DriverProfiles.AsNoTracking().SingleAsync(d => d.UserId == driverDto.Id);
            return (TripStatus: storedTrip.Status, storedTrip.DriverId, ProfileStatus: profile.Status);
        });
        Assert.Equal(TripStatus.Pending, state.TripStatus);
        Assert.Null(state.DriverId);
        Assert.Equal(DriverStatus.Available, state.ProfileStatus);

        // Al cambiar la preferencia el viaje pasa a ser compatible.
        (await driver.PatchAsJsonAsync("/api/drivers/me/preferences", new { acceptsPets = true }))
            .EnsureSuccessStatusCode();

        available = await driver.GetFromJsonAsync<List<TripDto>>("/api/trips/available");
        Assert.Contains(available!, t => t.Id == trip.Id);
        (await driver.PostAsync($"/api/trips/{trip.Id}/accept", null)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Available_y_Accept_excluyen_viaje_SINPE_si_el_chofer_no_acepta_SINPE()
    {
        var (passenger, _) = await NewPassengerAsync();
        var trip = await CreateTripAsync(passenger, paymentMethod: "Sinpe", hasPet: false);
        var (driver, _, _) = await NewDriverAsync(acceptsSinpe: false, acceptsPets: true);

        var available = await driver.GetFromJsonAsync<List<TripDto>>("/api/trips/available");
        Assert.DoesNotContain(available!, t => t.Id == trip.Id);

        var accept = await driver.PostAsync($"/api/trips/{trip.Id}/accept", null);
        Assert.Equal(HttpStatusCode.Conflict, accept.StatusCode);

        (await driver.PatchAsJsonAsync("/api/drivers/me/preferences", new { acceptsSinpe = true }))
            .EnsureSuccessStatusCode();

        available = await driver.GetFromJsonAsync<List<TripDto>>("/api/trips/available");
        Assert.Contains(available!, t => t.Id == trip.Id);
        (await driver.PostAsync($"/api/trips/{trip.Id}/accept", null)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Available_y_Accept_excluyen_viaje_por_tipo_de_unidad()
    {
        var (passenger, _) = await NewPassengerAsync();
        var trip = await CreateTripAsync(passenger, paymentMethod: "Cash", hasPet: false, unitType: "VAN");
        var (sedanDriver, _, _) = await NewDriverAsync(acceptsSinpe: true, acceptsPets: true, unitType: "SEDAN");

        var available = await sedanDriver.GetFromJsonAsync<List<TripDto>>("/api/trips/available");
        Assert.DoesNotContain(available!, t => t.Id == trip.Id);

        var reject = await sedanDriver.PostAsync($"/api/trips/{trip.Id}/accept", null);
        Assert.Equal(HttpStatusCode.Conflict, reject.StatusCode);

        var (vanDriver, _, _) = await NewDriverAsync(acceptsSinpe: true, acceptsPets: true, unitType: "VAN");
        var vanAvailable = await vanDriver.GetFromJsonAsync<List<TripDto>>("/api/trips/available");
        Assert.Contains(vanAvailable!, t => t.Id == trip.Id);

        (await vanDriver.PostAsync($"/api/trips/{trip.Id}/accept", null)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Viaje_legado_con_SEDAN_con_tilde_es_compatible_con_chofer_SEDAN()
    {
        var (passenger, _) = await NewPassengerAsync();
        var trip = await CreateTripAsync(passenger, paymentMethod: "Cash", hasPet: false, unitType: "SEDAN");

        // Simula un dato histórico guardado con tilde.
        await Factory.WithDbAsync(async db =>
        {
            var stored = await db.Trips.SingleAsync(t => t.Id == trip.Id);
            stored.UnitType = "SEDÁN";
            await db.SaveChangesAsync();
        });

        var (driver, _, _) = await NewDriverAsync(acceptsSinpe: true, acceptsPets: true, unitType: "SEDAN");

        var available = await driver.GetFromJsonAsync<List<TripDto>>("/api/trips/available");
        Assert.Contains(available!, t => t.Id == trip.Id);

        (await driver.PostAsync($"/api/trips/{trip.Id}/accept", null)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Viaje_con_unidad_CUALQUIERA_es_compatible_con_cualquier_chofer()
    {
        var (passenger, _) = await NewPassengerAsync();
        var trip = await CreateTripAsync(passenger, paymentMethod: "Cash", hasPet: false, unitType: null);
        Assert.Equal("CUALQUIERA", trip.UnitType);

        var (driver, _, _) = await NewDriverAsync(acceptsSinpe: true, acceptsPets: true, unitType: "RURAL");

        var available = await driver.GetFromJsonAsync<List<TripDto>>("/api/trips/available");
        Assert.Contains(available!, t => t.Id == trip.Id);

        (await driver.PostAsync($"/api/trips/{trip.Id}/accept", null)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Chofer_sin_perfil_mantiene_el_rechazo_seguro_en_Available_y_Accept()
    {
        var (passenger, _) = await NewPassengerAsync();
        var trip = await CreateTripAsync(passenger, paymentMethod: "Cash", hasPet: false);
        var (driver, driverDto, _) = await NewDriverAsync();

        await Factory.WithDbAsync(async db =>
        {
            var profile = await db.DriverProfiles.SingleAsync(d => d.UserId == driverDto.Id);
            db.DriverProfiles.Remove(profile);
            await db.SaveChangesAsync();
        });

        Assert.Equal(HttpStatusCode.Forbidden,
            (await driver.GetAsync("/api/trips/available")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await driver.PostAsync($"/api/trips/{trip.Id}/accept", null)).StatusCode);
    }

    [Fact]
    public async Task Chofer_creado_sin_preferencias_explicitas_ve_y_acepta_viaje_SINPE_con_mascota()
    {
        var admin = await AdminClientAsync();
        var suffix = NewSuffix();
        var email = $"default{suffix}@test.local";

        // Flujo real de alta de admin, sin PATCH de preferencias.
        var created = await admin.PostAsJsonAsync("/api/admin/drivers", new
        {
            fullName = "Chofer Default " + suffix,
            phone = NewPhone(),
            email,
            password = ApiFactory.DriverPassword,
            licensePlate = "D" + suffix[..6].ToUpperInvariant(),
            unitType = "SEDAN",
            currentZone = "Puntarenas Centro"
        });
        created.EnsureSuccessStatusCode();
        var driverDto = await ReadAsync<AdminDriverDto>(created);

        var stored = await Factory.WithDbAsync(db =>
            db.DriverProfiles.AsNoTracking().SingleAsync(d => d.UserId == driverDto.Id));
        Assert.True(stored.AcceptsSinpe);
        Assert.True(stored.AcceptsPets);

        var auth = await LoginAsync(email, ApiFactory.DriverPassword);
        var driver = WithToken(auth.AccessToken);
        (await driver.PatchAsJsonAsync("/api/drivers/me/status", new { status = "Available" }))
            .EnsureSuccessStatusCode();

        var (passenger, _) = await NewPassengerAsync();
        var trip = await CreateTripAsync(passenger, paymentMethod: "Sinpe", hasPet: true);

        var available = await driver.GetFromJsonAsync<List<TripDto>>("/api/trips/available");
        Assert.Contains(available!, t => t.Id == trip.Id);

        (await driver.PostAsync($"/api/trips/{trip.Id}/accept", null)).EnsureSuccessStatusCode();
    }
}
