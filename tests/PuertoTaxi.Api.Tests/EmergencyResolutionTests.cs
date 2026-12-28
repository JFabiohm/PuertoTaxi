using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using PuertoTaxi.Api.Contracts;
using Xunit;

namespace PuertoTaxi.Api.Tests;

/// <summary>Pruebas del cierre 10-33: nota del chofer intacta y nota de resolución separada.</summary>
public class EmergencyResolutionTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private async Task<EmergencyDto> TriggerAsync(string? note)
    {
        var (driver, _, _) = await NewDriverAsync();
        var res = await driver.PostAsJsonAsync("/api/emergency", new
        {
            latitude = 9.976m,
            longitude = -84.838m,
            note
        });
        res.EnsureSuccessStatusCode();
        return await ReadAsync<EmergencyDto>(res);
    }

    [Fact]
    public async Task Resolver_conserva_la_nota_del_chofer_y_guarda_la_nota_de_resolucion()
    {
        const string driverNote = "Chofer: me siguen dos sujetos en moto";
        var alert = await TriggerAsync(driverNote);

        // Al crear, la nota del chofer viaja en el DTO y aún no hay nota de resolución.
        Assert.Equal(driverNote, alert.Note);
        Assert.Null(alert.ResolutionNote);

        var admin = await AdminClientAsync();
        var active = await admin.GetFromJsonAsync<List<EmergencyDto>>("/api/emergency/active");
        Assert.Contains(active!, a => a.Id == alert.Id && a.Note == driverNote);

        var resolved = await admin.PostAsJsonAsync(
            $"/api/emergency/{alert.Id}/resolve",
            new { note = "  Atendida por la central  " });
        Assert.Equal(HttpStatusCode.NoContent, resolved.StatusCode);

        var persisted = await Factory.WithDbAsync(db =>
            db.EmergencyAlerts.AsNoTracking().SingleAsync(a => a.Id == alert.Id));

        Assert.False(persisted.IsActive);
        Assert.Equal(driverNote, persisted.Note);
        Assert.Equal("Atendida por la central", persisted.ResolutionNote);
        Assert.NotNull(persisted.ResolvedAtUtc);
        Assert.NotNull(persisted.ResolvedByUserId);
    }

    [Fact]
    public async Task Resolver_con_nota_mayor_a_300_caracteres_devuelve_400_y_mantiene_alerta_activa()
    {
        const string driverNote = "Nota original del chofer";
        var alert = await TriggerAsync(driverNote);
        var admin = await AdminClientAsync();

        var res = await admin.PostAsJsonAsync(
            $"/api/emergency/{alert.Id}/resolve",
            new { note = new string('A', 301) });

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);

        var persisted = await Factory.WithDbAsync(db =>
            db.EmergencyAlerts.AsNoTracking().SingleAsync(a => a.Id == alert.Id));

        Assert.True(persisted.IsActive);
        Assert.Equal(driverNote, persisted.Note);
        Assert.Null(persisted.ResolutionNote);
        Assert.Null(persisted.ResolvedAtUtc);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Resolver_sin_nota_o_con_nota_vacia_es_valido(string? resolutionNote)
    {
        const string driverNote = "Nota original del chofer";
        var alert = await TriggerAsync(driverNote);
        var admin = await AdminClientAsync();

        var res = await admin.PostAsJsonAsync(
            $"/api/emergency/{alert.Id}/resolve",
            new { note = resolutionNote });

        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);

        var persisted = await Factory.WithDbAsync(db =>
            db.EmergencyAlerts.AsNoTracking().SingleAsync(a => a.Id == alert.Id));

        Assert.False(persisted.IsActive);
        Assert.Equal(driverNote, persisted.Note);
        Assert.Null(persisted.ResolutionNote);
    }

    [Fact]
    public async Task Resolver_con_caracteres_de_control_devuelve_400()
    {
        var alert = await TriggerAsync("Nota original del chofer");
        var admin = await AdminClientAsync();

        var res = await admin.PostAsJsonAsync(
            $"/api/emergency/{alert.Id}/resolve",
            new { note = "Cierre\u0007con control" });

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);

        var persisted = await Factory.WithDbAsync(db =>
            db.EmergencyAlerts.AsNoTracking().SingleAsync(a => a.Id == alert.Id));
        Assert.True(persisted.IsActive);
    }
}
