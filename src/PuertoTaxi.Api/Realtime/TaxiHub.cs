using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using PuertoTaxi.Api.Contracts;
using PuertoTaxi.Api.Domain;
using PuertoTaxi.Api.Data;
using PuertoTaxi.Api.Security;

namespace PuertoTaxi.Api.Realtime;

[Authorize]
public sealed class TaxiHub(
    AppDbContext db,
    IConnectionTracker tracker,
    ILogger<TaxiHub> logger) : Hub
{
    public const string DriversGroup = "drivers";
    public const string AdminsGroup = "admins";

    public static string TripGroup(Guid tripId) => $"trip:{tripId}";

    private Guid RequireUserId()
    {
        var raw = Context.User?.FindFirstValue(AppClaims.UserId);
        return Guid.TryParse(raw, out var id)
            ? id
            : throw new HubException("Token sin identificador de usuario.");
    }

    private string? Role => Context.User?.FindFirstValue(AppClaims.Role);

    public override async Task OnConnectedAsync()
    {
        var me = RequireUserId();

        if (Role == nameof(UserRole.Admin)) await Groups.AddToGroupAsync(Context.ConnectionId, AdminsGroup);

        if (Role == nameof(UserRole.Driver))
        {
            // Solo choferes aprobados y activos reciben peticiones de viaje.
            var eligible = await db.Users.AsNoTracking().AnyAsync(u =>
                u.Id == me && u.IsActive && u.DriverProfile != null && u.DriverProfile.IsApproved);

            if (eligible)
                await Groups.AddToGroupAsync(Context.ConnectionId, DriversGroup);
            else
                logger.LogWarning("Chofer no aprobado/inactivo no se agrega a DriversGroup: {User}", me);
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, $"user:{me}");
        tracker.Add(me, Context);

        logger.LogInformation("SignalR conectado: {User} ({Role})", me, Role);
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        tracker.Remove(Context.ConnectionId);
        await base.OnDisconnectedAsync(exception);
    }

    /// <summary>Unirse al canal de un viaje. Solo pasajero asignado, chofer asignado o admin.</summary>
    public async Task<bool> JoinTrip(Guid tripId)
    {
        var me = RequireUserId();

        var allowed = await db.Trips.AnyAsync(t =>
            t.Id == tripId &&
            (t.PassengerId == me || t.DriverId == me || Role == nameof(UserRole.Admin)));

        if (!allowed)
        {
            logger.LogWarning("Intento de unirse a viaje ajeno {TripId} por {User}", tripId, me);
            return false;
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, TripGroup(tripId));
        return true;
    }

    public Task LeaveTrip(Guid tripId) =>
        Groups.RemoveFromGroupAsync(Context.ConnectionId, TripGroup(tripId));
}
