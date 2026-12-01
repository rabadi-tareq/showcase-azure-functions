using System.Collections.Concurrent;

namespace HttpTriggersShowcase.Services;

/// <summary>Remembers webhook event ids inside the tolerance window so a captured request cannot be replayed.</summary>
public interface IWebhookReplayGuard
{
    /// <summary>Returns true the first time an id is seen; false for a replay.</summary>
    Task<bool> TryRegisterAsync(string eventId, DateTimeOffset now, TimeSpan window, CancellationToken cancellationToken);
}

public sealed class InMemoryWebhookReplayGuard : IWebhookReplayGuard
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _seen = new();

    public Task<bool> TryRegisterAsync(string eventId, DateTimeOffset now, TimeSpan window, CancellationToken cancellationToken)
    {
        foreach (var pair in _seen)
        {
            if (now - pair.Value > window)
            {
                _seen.TryRemove(pair.Key, out _);
            }
        }

        return Task.FromResult(_seen.TryAdd(eventId, now));
    }
}
