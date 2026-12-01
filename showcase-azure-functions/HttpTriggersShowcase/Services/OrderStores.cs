using System.Collections.Concurrent;
using HttpTriggersShowcase.Models;

namespace HttpTriggersShowcase.Services;

public enum IdempotencyState
{
    Started,
    InProgress,
    Completed,
}

public sealed record StoredOrderResponse(Guid OrderId, string Location);

public sealed record IdempotencyBeginResult(IdempotencyState State, StoredOrderResponse? Stored);

public interface IIdempotencyStore
{
    /// <summary>Atomic check-and-set: only one concurrent caller gets <see cref="IdempotencyState.Started"/>.</summary>
    Task<IdempotencyBeginResult> TryBeginAsync(string key, CancellationToken cancellationToken);

    Task CompleteAsync(string key, StoredOrderResponse response, CancellationToken cancellationToken);

    Task ReleaseAsync(string key, CancellationToken cancellationToken);
}

public sealed class InMemoryIdempotencyStore : IIdempotencyStore
{
    private sealed record Entry(IdempotencyState State, StoredOrderResponse? Stored);

    private readonly ConcurrentDictionary<string, Entry> _entries = new();

    public Task<IdempotencyBeginResult> TryBeginAsync(string key, CancellationToken cancellationToken)
    {
        var started = new Entry(IdempotencyState.InProgress, null);
        if (_entries.TryAdd(key, started))
        {
            return Task.FromResult(new IdempotencyBeginResult(IdempotencyState.Started, null));
        }

        var existing = _entries[key];
        return Task.FromResult(new IdempotencyBeginResult(existing.State, existing.Stored));
    }

    public Task CompleteAsync(string key, StoredOrderResponse response, CancellationToken cancellationToken)
    {
        _entries[key] = new Entry(IdempotencyState.Completed, response);
        return Task.CompletedTask;
    }

    public Task ReleaseAsync(string key, CancellationToken cancellationToken)
    {
        _entries.TryRemove(key, out _);
        return Task.CompletedTask;
    }
}

public interface IOrderStatusStore
{
    Task SetAsync(OrderStatusRecord record, CancellationToken cancellationToken);

    Task<OrderStatusRecord?> GetAsync(Guid orderId, CancellationToken cancellationToken);

    Task<IReadOnlyList<OrderStatusRecord>> ListAsync(CancellationToken cancellationToken);

    Task<int> DeleteOlderThanAsync(DateTimeOffset cutoff, CancellationToken cancellationToken);
}

public sealed class InMemoryOrderStatusStore : IOrderStatusStore
{
    private readonly ConcurrentDictionary<Guid, OrderStatusRecord> _records = new();

    public Task SetAsync(OrderStatusRecord record, CancellationToken cancellationToken)
    {
        _records[record.OrderId] = record;
        return Task.CompletedTask;
    }

    public Task<OrderStatusRecord?> GetAsync(Guid orderId, CancellationToken cancellationToken)
    {
        _records.TryGetValue(orderId, out var record);
        return Task.FromResult(record);
    }

    public Task<IReadOnlyList<OrderStatusRecord>> ListAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<OrderStatusRecord>>(_records.Values.ToList());

    public Task<int> DeleteOlderThanAsync(DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        var removed = 0;
        foreach (var pair in _records)
        {
            if (pair.Value.UpdatedAt < cutoff && _records.TryRemove(pair.Key, out _))
            {
                removed++;
            }
        }

        return Task.FromResult(removed);
    }
}
