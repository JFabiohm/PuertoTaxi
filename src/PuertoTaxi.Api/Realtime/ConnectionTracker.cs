using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;

namespace PuertoTaxi.Api.Realtime;

public sealed record TrackedConnection(string ConnectionId, Guid UserId, HubCallerContext Context);

/// <summary>
/// Registro en memoria de conexiones SignalR activas por usuario para que la
/// administración pueda sacar de grupos y abortar conexiones de un chofer
/// desactivado o no aprobado sin esperar a que cierre el socket.
/// </summary>
public interface IConnectionTracker
{
    void Add(Guid userId, HubCallerContext context);
    void Remove(string connectionId);
    IReadOnlyList<TrackedConnection> ForUser(Guid userId);
}

public sealed class ConnectionTracker : IConnectionTracker
{
    private readonly ConcurrentDictionary<string, (Guid UserId, HubCallerContext Context)> _connections = new();

    public void Add(Guid userId, HubCallerContext context) =>
        _connections[context.ConnectionId] = (userId, context);

    public void Remove(string connectionId) => _connections.TryRemove(connectionId, out _);

    public IReadOnlyList<TrackedConnection> ForUser(Guid userId) =>
        _connections.Values
            .Where(value => value.UserId == userId)
            .Select(value => new TrackedConnection(value.Context.ConnectionId, value.UserId, value.Context))
            .ToList();
}
