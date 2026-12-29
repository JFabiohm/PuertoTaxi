using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;

namespace PuertoTaxi.Api.Tests;

public sealed class RealtimeHubTests(ApiFactory factory) : IntegrationTestBase(factory)
{
    private HubConnection CreateHubConnection(string accessToken) => new HubConnectionBuilder()
        .WithUrl(new Uri(Factory.Server.BaseAddress, "/hubs/taxi"), options =>
        {
            options.AccessTokenProvider = () => Task.FromResult<string?>(accessToken);
            options.HttpMessageHandlerFactory = _ => Factory.Server.CreateHandler();
            options.Transports = HttpTransportType.LongPolling;
        })
        .ConfigureLogging(logging => logging.AddConsole().SetMinimumLevel(LogLevel.Debug))
        .Build();

    [Fact]
    public async Task JoinTrip_de_otro_pasajero_devuelve_false()
    {
        var (owner, _) = await NewPassengerAsync();
        var trip = await NewTripAsync(owner);
        var (_, auth) = await NewPassengerAsync();
        await using var hub = CreateHubConnection(auth.AccessToken);
        Exception? closedError = null;
        hub.Closed += error =>
        {
            closedError = error;
            return Task.CompletedTask;
        };

        await hub.StartAsync();
        Assert.Equal(HubConnectionState.Connected, hub.State);
        bool joined;
        try
        {
            joined = await hub.InvokeAsync<bool>("JoinTrip", trip.Id);
        }
        catch (Exception exception)
        {
            Assert.Fail($"Hub cerró la conexión. Hub error: {closedError}; invoke error: {exception}");
            return;
        }

        Assert.False(joined);
    }

    [Fact]
    public async Task DriverLocationUpdated_llega_al_admin_pero_no_al_chofer()
    {
        var (driver, _, _) = await NewDriverAsync();
        var admin = await AdminClientAsync();
        var adminToken = admin.DefaultRequestHeaders.Authorization!.Parameter!;
        await using var adminHub = CreateHubConnection(adminToken);
        await using var driverHub = CreateHubConnection(driver.DefaultRequestHeaders.Authorization!.Parameter!);
        var adminEvents = new List<JsonElement>();
        var driverEvents = new List<JsonElement>();
        var adminSignal = new SemaphoreSlim(0);
        adminHub.On<JsonElement>("DriverLocationUpdated", payload =>
        {
            lock (adminEvents) adminEvents.Add(payload);
            adminSignal.Release();
        });
        driverHub.On<JsonElement>("DriverLocationUpdated", payload =>
        {
            lock (driverEvents) driverEvents.Add(payload);
        });

        await adminHub.StartAsync();
        await driverHub.StartAsync();

        // Dos ubicaciones: la segunda actúa de marcador. Cuando el admin recibe ambas,
        // el servidor ya despachó a todos los grupos y el chofer no debió recibir nada.
        foreach (var latitude in new[] { 9.9650m, 9.9651m })
        {
            var response = await driver.PatchAsJsonAsync("/api/drivers/me/location", new
            {
                latitude,
                longitude = -84.8200m
            });
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        for (var i = 0; i < 2; i++)
        {
            Assert.True(await adminSignal.WaitAsync(TimeSpan.FromSeconds(5)));
        }

        lock (adminEvents) Assert.Equal(2, adminEvents.Count);
        lock (driverEvents) Assert.Empty(driverEvents);
    }

    [Fact]
    public async Task TripDriverLocationUpdated_llega_al_pasajero_asignado_con_marca_del_servidor()
    {
        var (passenger, passengerAuth) = await NewPassengerAsync();
        var trip = await NewTripAsync(passenger);
        var (driver, driverDto, _) = await NewDriverAsync();
        (await driver.PostAsync($"/api/trips/{trip.Id}/accept", null)).EnsureSuccessStatusCode();
        await using var hub = CreateHubConnection(passengerAuth.AccessToken);
        var received = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        hub.On<JsonElement>("TripDriverLocationUpdated", payload => received.TrySetResult(payload));

        await hub.StartAsync();
        Assert.True(await hub.InvokeAsync<bool>("JoinTrip", trip.Id));

        var response = await driver.PatchAsJsonAsync("/api/drivers/me/location", new
        {
            latitude = 9.9771m,
            longitude = -84.8390m
        });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        var payload = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(trip.Id, payload.GetProperty("tripId").GetGuid());
        Assert.Equal(driverDto.Id, payload.GetProperty("driverId").GetGuid());
        Assert.Equal(9.9771m, payload.GetProperty("latitude").GetDecimal());
        Assert.True(payload.GetProperty("updatedUtc").GetDateTime() <= DateTime.UtcNow);
    }

    [Fact]
    public async Task Pasajero_no_puede_consultar_la_flota_de_choferes()
    {
        var (passenger, _) = await NewPassengerAsync();

        var response = await passenger.GetAsync("/api/drivers");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
