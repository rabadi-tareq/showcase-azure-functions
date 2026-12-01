using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using HttpTriggersShowcase.Models;
using HttpTriggersShowcase.Options;
using Microsoft.Extensions.Options;

namespace HttpTriggersShowcase.Services;

internal static class BlobStateJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static BlobContainerClient Container(StorageOptions options)
    {
        var container = new BlobContainerClient(options.ConnectionString, options.StateContainer);
        container.CreateIfNotExists();
        return container;
    }

    public static BinaryData Serialize<T>(T value) => BinaryData.FromBytes(JsonSerializer.SerializeToUtf8Bytes(value, Options));
}

/// <summary>Durable, multi-instance idempotency store. Atomicity comes from blob create with If-None-Match: *.</summary>
public sealed class BlobIdempotencyStore(IOptions<StorageOptions> options) : IIdempotencyStore
{
    private sealed record Entry(IdempotencyState State, StoredOrderResponse? Stored);

    private readonly BlobContainerClient _container = BlobStateJson.Container(options.Value);

    private BlobClient Blob(string key) =>
        _container.GetBlobClient("idempotency/" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))));

    public async Task<IdempotencyBeginResult> TryBeginAsync(string key, CancellationToken cancellationToken)
    {
        var blob = Blob(key);
        try
        {
            await blob.UploadAsync(
                BlobStateJson.Serialize(new Entry(IdempotencyState.InProgress, null)),
                new BlobUploadOptions { Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All } },
                cancellationToken);
            return new IdempotencyBeginResult(IdempotencyState.Started, null);
        }
        catch (RequestFailedException ex) when (ex.Status is 409 or 412)
        {
            var content = await blob.DownloadContentAsync(cancellationToken);
            var existing = content.Value.Content.ToObjectFromJson<Entry>(BlobStateJson.Options)!;
            return new IdempotencyBeginResult(existing.State, existing.Stored);
        }
    }

    public async Task CompleteAsync(string key, StoredOrderResponse response, CancellationToken cancellationToken) =>
        await Blob(key).UploadAsync(
            BlobStateJson.Serialize(new Entry(IdempotencyState.Completed, response)),
            overwrite: true,
            cancellationToken);

    public async Task ReleaseAsync(string key, CancellationToken cancellationToken) =>
        await Blob(key).DeleteIfExistsAsync(cancellationToken: cancellationToken);
}

public sealed class BlobOrderStatusStore(IOptions<StorageOptions> options) : IOrderStatusStore
{
    private readonly BlobContainerClient _container = BlobStateJson.Container(options.Value);

    private BlobClient Blob(Guid orderId) => _container.GetBlobClient($"status/{orderId:N}");

    public async Task SetAsync(OrderStatusRecord record, CancellationToken cancellationToken) =>
        await Blob(record.OrderId).UploadAsync(BlobStateJson.Serialize(record), overwrite: true, cancellationToken);

    public async Task<OrderStatusRecord?> GetAsync(Guid orderId, CancellationToken cancellationToken)
    {
        try
        {
            var content = await Blob(orderId).DownloadContentAsync(cancellationToken);
            return content.Value.Content.ToObjectFromJson<OrderStatusRecord>(BlobStateJson.Options);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<OrderStatusRecord>> ListAsync(CancellationToken cancellationToken)
    {
        var result = new List<OrderStatusRecord>();
        await foreach (var item in _container.GetBlobsAsync(BlobTraits.None, BlobStates.None, "status/", cancellationToken))
        {
            var content = await _container.GetBlobClient(item.Name).DownloadContentAsync(cancellationToken);
            var record = content.Value.Content.ToObjectFromJson<OrderStatusRecord>(BlobStateJson.Options);
            if (record is not null)
            {
                result.Add(record);
            }
        }

        return result;
    }

    public async Task<int> DeleteOlderThanAsync(DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        var removed = 0;
        await foreach (var item in _container.GetBlobsAsync(BlobTraits.None, BlobStates.None, "status/", cancellationToken))
        {
            if (item.Properties.LastModified < cutoff
                && await _container.DeleteBlobIfExistsAsync(item.Name, cancellationToken: cancellationToken))
            {
                removed++;
            }
        }

        return removed;
    }
}

public interface IIdempotencyCleaner
{
    Task<int> DeleteOlderThanAsync(DateTimeOffset cutoff, CancellationToken cancellationToken);
}

public sealed class BlobIdempotencyCleaner(IOptions<StorageOptions> options) : IIdempotencyCleaner
{
    private readonly BlobContainerClient _container = BlobStateJson.Container(options.Value);

    public async Task<int> DeleteOlderThanAsync(DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        var removed = 0;
        foreach (var prefix in new[] { "idempotency/", "replay/" })
        {
            await foreach (var item in _container.GetBlobsAsync(BlobTraits.None, BlobStates.None, prefix, cancellationToken))
            {
                if (item.Properties.LastModified < cutoff
                    && await _container.DeleteBlobIfExistsAsync(item.Name, cancellationToken: cancellationToken))
                {
                    removed++;
                }
            }
        }

        return removed;
    }
}

public sealed class NoOpIdempotencyCleaner : IIdempotencyCleaner
{
    public Task<int> DeleteOlderThanAsync(DateTimeOffset cutoff, CancellationToken cancellationToken) => Task.FromResult(0);
}
