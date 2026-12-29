using Microsoft.AspNetCore.SignalR;
using PuertoTaxi.Api.Contracts;

namespace PuertoTaxi.Api.Realtime;

public interface IRealtimeNotifier
{
    Task TripCreatedAsync(Guid tripId, string zone, CancellationToken ct);
    Task TripUpdatedAsync(Guid tripId, CancellationToken ct);
    Task DriverLocationUpdatedAsync(Guid driverId, decimal latitude, decimal longitude, CancellationToken ct);
    Task TripDriverLocationUpdatedAsync(Guid tripId, Guid driverId, decimal latitude, decimal longitude, DateTime updatedUtc, CancellationToken ct);
    Task MessageAsync(Guid tripId, MessageDto message, CancellationToken ct);
    Task EmergencyCreatedAsync(EmergencyDto emergency, CancellationToken ct);
    Task EmergencyResolvedAsync(Guid alertId, CancellationToken ct);
    Task DisconnectUserAsync(Guid userId, CancellationToken ct);
}

public sealed class SignalRNotifier(IHubContext<TaxiHub> hub, IConnectionTracker tracker) : IRealtimeNotifier
{
    public Task TripCreatedAsync(Guid tripId, string zone, CancellationToken ct) =>
        hub.Clients.Group(TaxiHub.DriversGroup).SendAsync("TripCreated", new { tripId, zone }, ct);

    public Task TripUpdatedAsync(Guid tripId, CancellationToken ct) =>
        hub.Clients.Group(TaxiHub.TripGroup(tripId)).SendAsync("TripUpdated", new { tripId }, ct);

    public Task DriverLocationUpdatedAsync(Guid driverId, decimal latitude, decimal longitude, CancellationToken ct) =>
        hub.Clients.Group(TaxiHub.AdminsGroup)
            .SendAsync("DriverLocationUpdated", new { driverId, latitude, longitude }, ct);

    // La ubicación individual se comparte solo con el pasajero/chofer/admin del viaje.
    public Task TripDriverLocationUpdatedAsync(Guid tripId, Guid driverId, decimal latitude, decimal longitude, DateTime updatedUtc, CancellationToken ct) =>
        hub.Clients.Group(TaxiHub.TripGroup(tripId))
            .SendAsync("TripDriverLocationUpdated", new { tripId, driverId, latitude, longitude, updatedUtc }, ct);

    public Task MessageAsync(Guid tripId, MessageDto message, CancellationToken ct) =>
        hub.Clients.Group(TaxiHub.TripGroup(tripId)).SendAsync("Message", message, ct);

    public Task EmergencyCreatedAsync(EmergencyDto emergency, CancellationToken ct) =>
        hub.Clients.Groups(TaxiHub.AdminsGroup, TaxiHub.DriversGroup)
            .SendAsync("EmergencyCreated", emergency, ct);

    public Task EmergencyResolvedAsync(Guid alertId, CancellationToken ct) =>
        hub.Clients.Group(TaxiHub.AdminsGroup).SendAsync("EmergencyResolved", new { alertId }, ct);

    public async Task DisconnectUserAsync(Guid userId, CancellationToken ct)
    {
        foreach (var connection in tracker.ForUser(userId))
        {
            try
            {
                await hub.Groups.RemoveFromGroupAsync(connection.ConnectionId, TaxiHub.DriversGroup, ct);
            }
            catch (Exception)
            {
                // La conexión pudo haberse cerrado entre el snapshot y este punto.
            }

            try
            {
                connection.Context.Abort();
            }
            catch (Exception)
            {
                // Igual: si ya está cerrada, abortar no es necesario.
            }
        }
    }
}
