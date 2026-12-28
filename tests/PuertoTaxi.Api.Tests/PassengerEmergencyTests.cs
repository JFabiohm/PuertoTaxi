using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using PuertoTaxi.Api.Contracts;
using PuertoTaxi.Api.Domain;
using PuertoTaxi.Api.Services;
using Xunit;

namespace PuertoTaxi.Api.Tests;

/// <summary>
/// Emergencias de pasajeros: persistencia previa al envío, plantilla de WhatsApp,
/// estados de entrega visibles en admin, permisos y métrica de las últimas 24 h.
/// </summary>
public class PassengerEmergencyTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private static async Task<(HttpClient Client, AuthResponse Auth, string Phone)> NewPassengerAsync(ApiFactory factory)
    {
        var phone = "5068" + Random.Shared.NextInt64(10_000_000, 99_999_999);
        var anon = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var request = await anon.PostAsJsonAsync("/api/auth/otp/request", new { phone });
        request.EnsureSuccessStatusCode();

        var code = factory.Sms.LastCodeFor(phone);
        Assert.NotNull(code);

        var verify = await anon.PostAsJsonAsync("/api/auth/otp/verify", new { phone, code });
        verify.EnsureSuccessStatusCode();

        var auth = await ReadAsync<AuthResponse>(verify);
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return (client, auth, phone);
    }

    private static async Task<HttpClient> AdminClientAsync(ApiFactory factory)
    {
        var anon = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var login = await anon.PostAsJsonAsync("/api/auth/login", new
        {
            email = ApiFactory.AdminEmail,
            password = ApiFactory.AdminPassword
        });
        login.EnsureSuccessStatusCode();

        var auth = await ReadAsync<AuthResponse>(login);
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return client;
    }

    // ------------------------------------------------------------ sin canal configurado
    [Fact]
    public async Task Sin_canal_persiste_la_emergencia_como_fallida_y_responde_503_con_911()
    {
        var (passenger, auth, _) = await NewPassengerAsync(Factory);
        (await passenger.PatchAsJsonAsync("/api/me", new { fullName = "Ana Pérez" })).EnsureSuccessStatusCode();

        var res = await passenger.PostAsJsonAsync("/api/emergency/passenger", new
        {
            description = "  Necesito ayuda en la calle  ",
            latitude = 9.976m,
            longitude = -84.838m
        });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
        var body = await res.Content.ReadAsStringAsync();
        Assert.Contains("9-1-1", body);

        var persisted = await Factory.WithDbAsync(db =>
            db.PassengerEmergencies.AsNoTracking()
                .SingleAsync(e => e.PassengerId == auth.User.Id));

        Assert.Equal("Necesito ayuda en la calle", persisted.Description);
        Assert.Equal(9.976m, persisted.Latitude);
        Assert.Equal(-84.838m, persisted.Longitude);
        Assert.Equal(EmergencyDeliveryStatus.Failed, persisted.DeliveryStatus);
        Assert.Equal("Canal de WhatsApp no configurado", persisted.DeliveryError);
        Assert.Null(persisted.DeliveredAtUtc);

        var audits = await Factory.WithDbAsync(db =>
            db.AuditLogs.AsNoTracking()
                .Where(a => a.EntityId == persisted.Id.ToString())
                .Select(a => a.Action)
                .ToListAsync());
        Assert.Contains("passenger.emergency.created", audits);
        Assert.Contains("passenger.emergency.failed", audits);

        // La central la ve en el endpoint admin con sus campos y estado de entrega.
        var admin = await AdminClientAsync(Factory);
        var list = await admin.GetFromJsonAsync<List<PassengerEmergencyDto>>(
            "/api/emergency/passenger", JsonOpts);
        var row = Assert.Single(list!, e => e.Id == persisted.Id);
        Assert.Equal(auth.User.Id, row.PassengerId);
        Assert.Equal("Ana Pérez", row.PassengerName);
        Assert.False(string.IsNullOrWhiteSpace(row.PassengerPhone));
        Assert.Equal("Necesito ayuda en la calle", row.Description);
        Assert.Equal("Failed", row.DeliveryStatus);
        Assert.Equal("Canal de WhatsApp no configurado", row.DeliveryError);

        var stats = await admin.GetFromJsonAsync<AdminStatsDto>("/api/admin/stats", JsonOpts);
        Assert.True(stats!.PassengerEmergenciesLast24h >= 1);
    }

    [Fact]
    public async Task Solo_admin_puede_leer_las_emergencias_de_pasajeros()
    {
        var (passenger, auth, _) = await NewPassengerAsync(Factory);

        var created = await passenger.PostAsJsonAsync("/api/emergency/passenger", new
        {
            description = "Emergencia de prueba",
            latitude = 9.976m,
            longitude = -84.838m
        });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, created.StatusCode);

        var persistedId = await Factory.WithDbAsync(db =>
            db.PassengerEmergencies.AsNoTracking()
                .Where(e => e.PassengerId == auth.User.Id)
                .Select(e => e.Id)
                .SingleAsync());

        // Anónimo, pasajero y chofer quedan fuera.
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await Anon.GetAsync("/api/emergency/passenger")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await passenger.GetAsync("/api/emergency/passenger")).StatusCode);

        var (driver, _, _) = await NewDriverAsync();
        Assert.Equal(HttpStatusCode.Forbidden,
            (await driver.GetAsync("/api/emergency/passenger")).StatusCode);

        // La alerta 10-33 del chofer no se mezcla con las emergencias de pasajeros.
        var driverEmergency = await driver.PostAsJsonAsync("/api/emergency", new
        {
            latitude = 9.976m,
            longitude = -84.838m,
            note = "10-33 de chofer"
        });
        driverEmergency.EnsureSuccessStatusCode();

        var admin = await AdminClientAsync(Factory);
        var list = await admin.GetFromJsonAsync<List<PassengerEmergencyDto>>(
            "/api/emergency/passenger", JsonOpts);

        Assert.NotNull(list);
        Assert.Contains(list!, e => e.Id == persistedId);
        Assert.All(list!, e => Assert.NotEqual(Guid.Empty, e.PassengerId));
        Assert.DoesNotContain(list!, e => e.Description.Contains("10-33 de chofer"));
    }

    // ------------------------------------------------------------ envío exitoso
    [Fact]
    public async Task Con_canal_configurado_marca_enviada_y_responde_sent_emergency_id()
    {
        var fake = new FakeWhatsAppSender();
        using var localFactory = new ApiFactory(fake);
        var (passenger, auth, phone) = await NewPassengerAsync(localFactory);

        var res = await passenger.PostAsJsonAsync("/api/emergency/passenger", new
        {
            description = "  Me siento mal en el parque  ",
            latitude = 9.976m,
            longitude = -84.838m
        });

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        Assert.True(doc.RootElement.GetProperty("sent").GetBoolean());
        var emergencyId = doc.RootElement.GetProperty("emergencyId").GetGuid();

        Assert.Equal(1, fake.Calls);
        Assert.Equal("Me siento mal en el parque", fake.LastDescription);
        Assert.Equal(9.976m, fake.LastLatitude);
        Assert.Equal(-84.838m, fake.LastLongitude);

        var persisted = await localFactory.WithDbAsync(db =>
            db.PassengerEmergencies.AsNoTracking().SingleAsync(e => e.Id == emergencyId));

        Assert.Equal(auth.User.Id, persisted.PassengerId);
        Assert.Equal(EmergencyDeliveryStatus.Sent, persisted.DeliveryStatus);
        Assert.NotNull(persisted.DeliveredAtUtc);
        Assert.Null(persisted.DeliveryError);

        var admin = await AdminClientAsync(localFactory);
        var list = await admin.GetFromJsonAsync<List<PassengerEmergencyDto>>(
            "/api/emergency/passenger", JsonOpts);
        var row = Assert.Single(list!, e => e.Id == emergencyId);
        Assert.Equal(phone, row.PassengerPhone);
        Assert.Equal("Sent", row.DeliveryStatus);
        Assert.Null(row.DeliveryError);
        Assert.NotNull(row.DeliveredAtUtc);
    }

    // ------------------------------------------------------------ fallo del proveedor
    [Fact]
    public async Task Fallo_de_envio_persiste_fallida_responde_error_con_911_y_audita()
    {
        var fake = new FakeWhatsAppSender
        {
            ExceptionToThrow = new HttpRequestException("Bearer token-secreto rechazado")
        };
        using var localFactory = new ApiFactory(fake);
        var (passenger, auth, _) = await NewPassengerAsync(localFactory);

        var res = await passenger.PostAsJsonAsync("/api/emergency/passenger", new
        {
            description = "Hay un accidente",
            latitude = 9.976m,
            longitude = -84.838m
        });

        Assert.Equal(HttpStatusCode.BadGateway, res.StatusCode);
        var body = await res.Content.ReadAsStringAsync();
        Assert.Contains("9-1-1", body);
        Assert.DoesNotContain("token-secreto", body);
        Assert.DoesNotContain("StackTrace", body, StringComparison.OrdinalIgnoreCase);

        var persisted = await localFactory.WithDbAsync(db =>
            db.PassengerEmergencies.AsNoTracking()
                .SingleAsync(e => e.PassengerId == auth.User.Id));

        Assert.Equal(EmergencyDeliveryStatus.Failed, persisted.DeliveryStatus);
        Assert.Null(persisted.DeliveredAtUtc);
        Assert.False(string.IsNullOrWhiteSpace(persisted.DeliveryError));
        Assert.True(persisted.DeliveryError!.Length <= 300);
        Assert.DoesNotContain("token-secreto", persisted.DeliveryError);

        var audit = await localFactory.WithDbAsync(db =>
            db.AuditLogs.AsNoTracking()
                .Where(a => a.EntityId == persisted.Id.ToString())
                .Select(a => a.Action)
                .ToListAsync());
        Assert.Contains("passenger.emergency.created", audit);
        Assert.Contains("passenger.emergency.failed", audit);

        var admin = await AdminClientAsync(localFactory);
        var list = await admin.GetFromJsonAsync<List<PassengerEmergencyDto>>(
            "/api/emergency/passenger", JsonOpts);
        var row = Assert.Single(list!, e => e.Id == persisted.Id);
        Assert.Equal("Failed", row.DeliveryStatus);
        Assert.Equal(persisted.DeliveryError, row.DeliveryError);
    }

    [Fact]
    public async Task Coordenadas_0_0_se_rechazan_sin_persistir()
    {
        var (passenger, auth, _) = await NewPassengerAsync(Factory);

        var res = await passenger.PostAsJsonAsync("/api/emergency/passenger", new
        {
            description = "Sin GPS",
            latitude = 0,
            longitude = 0
        });

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var count = await Factory.WithDbAsync(db =>
            db.PassengerEmergencies.CountAsync(e => e.PassengerId == auth.User.Id));
        Assert.Equal(0, count);
    }

    [Fact]
    public async Task Admin_passengers_marca_HasEmergency_por_PassengerEmergency()
    {
        var (passenger, auth, phone) = await NewPassengerAsync(Factory);
        var admin = await AdminClientAsync(Factory);

        var before = await admin.GetFromJsonAsync<List<AdminPassengerDto>>("/api/admin/passengers", JsonOpts);
        Assert.False(before!.Single(p => p.Phone == phone).HasEmergency);

        // La emergencia de pasajero persiste aunque luego falle el canal (503).
        var res = await passenger.PostAsJsonAsync("/api/emergency/passenger", new
        {
            description = "Emergencia sin alerta de chofer",
            latitude = 9.976m,
            longitude = -84.838m
        });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);

        var after = await admin.GetFromJsonAsync<List<AdminPassengerDto>>("/api/admin/passengers", JsonOpts);
        Assert.True(after!.Single(p => p.Phone == phone).HasEmergency);
        Assert.True(await Factory.WithDbAsync(db =>
            db.PassengerEmergencies.AnyAsync(e => e.PassengerId == auth.User.Id)));
    }

    private sealed class FakeWhatsAppSender : IWhatsAppSender
    {
        public bool IsConfigured => true;
        public bool IsOtpConfigured => false;
        public Exception? ExceptionToThrow { get; init; }
        public int Calls { get; private set; }
        public string? LastDescription { get; private set; }
        public decimal LastLatitude { get; private set; }
        public decimal LastLongitude { get; private set; }

        public Task SendPassengerEmergencyAsync(
            string description, decimal latitude, decimal longitude, CancellationToken ct)
        {
            Calls++;
            LastDescription = description;
            LastLatitude = latitude;
            LastLongitude = longitude;

            return ExceptionToThrow is null
                ? Task.CompletedTask
                : Task.FromException(ExceptionToThrow);
        }

        public Task SendOtpAsync(string phone, string code, CancellationToken ct) => Task.CompletedTask;
    }
}
