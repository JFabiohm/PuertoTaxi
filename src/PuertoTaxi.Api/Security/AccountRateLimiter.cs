using System.Collections.Concurrent;

namespace PuertoTaxi.Api.Security;

/// <summary>
/// Límite por cuenta (email o teléfono normalizado) para login/OTP. Se aplica
/// en los endpoints después del model binding, porque el particionador de
/// ASP.NET Core corre antes de leer el body y no conoce la cuenta. El límite
/// global por IP sigue activo para frenar abuso desde una misma dirección;
/// este límite evita que un proxy compartido agote la cuota de todos.
/// </summary>
public sealed class AccountRateLimiter
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    private readonly ConcurrentDictionary<string, Bucket> _buckets = new(StringComparer.Ordinal);
    private long _calls;

    private sealed class Bucket
    {
        public DateTime WindowStartUtc;
        public int Count;
    }

    public bool TryAcquire(string key, int permitLimit)
    {
        if (permitLimit <= 0) return false;

        var now = DateTime.UtcNow;
        var bucket = _buckets.GetOrAdd(key, _ => new Bucket { WindowStartUtc = now });
        lock (bucket)
        {
            if (now - bucket.WindowStartUtc >= Window)
            {
                bucket.WindowStartUtc = now;
                bucket.Count = 0;
            }

            if (bucket.Count >= permitLimit)
                return false;

            bucket.Count++;
        }

        // Poda ocasional para no acumular claves indefinidamente.
        if ((Interlocked.Increment(ref _calls) & 1023) == 0)
            Prune(now);

        return true;
    }

    private void Prune(DateTime now)
    {
        foreach (var pair in _buckets)
        {
            if (now - pair.Value.WindowStartUtc <= Window * 2) continue;

            lock (pair.Value)
            {
                if (now - pair.Value.WindowStartUtc > Window * 2)
                    _buckets.TryRemove(pair.Key, out _);
            }
        }
    }
}
