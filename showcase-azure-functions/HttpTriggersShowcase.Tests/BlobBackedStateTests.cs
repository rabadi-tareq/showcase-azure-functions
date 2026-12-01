using System.Net.Sockets;
using System.Text;
using Azure.Storage.Blobs;
using HttpTriggersShowcase.Models;
using HttpTriggersShowcase.Options;
using HttpTriggersShowcase.Services;

namespace HttpTriggersShowcase.Tests;

/// <summary>Integration facts that need a blob endpoint (the local Azurite container). Skipped when it is unreachable.</summary>
internal static class AzuriteFixture
{
    // Well-known public Azurite development account; not a secret.
    private const string DevAccountKey =
        "Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==";

    public static string BlobEndpoint { get; } =
        Environment.GetEnvironmentVariable("SHOWCASE_AZURITE_BLOB_ENDPOINT") ?? "http://127.0.0.1:11000/devstoreaccount1";

    public static string ConnectionString =>
        $"DefaultEndpointsProtocol=http;AccountName=devstoreaccount1;AccountKey={DevAccountKey};BlobEndpoint={BlobEndpoint};";

    public static bool IsAvailable()
    {
        try
        {
            var uri = new Uri(BlobEndpoint);
            using var client = new TcpClient();
            return client.ConnectAsync(uri.Host, uri.Port).Wait(TimeSpan.FromSeconds(1)) && client.Connected;
        }
        catch
        {
            return false;
        }
    }

    public static StorageOptions NewOptions(string? uploadContainer = null) => new()
    {
        ConnectionString = ConnectionString,
        StateContainer = "test-state-" + Guid.NewGuid().ToString("N")[..16],
        UploadContainer = uploadContainer ?? "test-upload-" + Guid.NewGuid().ToString("N")[..16],
    };
}

public sealed class AzuriteFactAttribute : FactAttribute
{
    public AzuriteFactAttribute()
    {
        if (!AzuriteFixture.IsAvailable())
        {
            Skip = $"Azurite blob endpoint {AzuriteFixture.BlobEndpoint} is not reachable.";
        }
    }
}

public class BlobBackedStateTests
{
    private static readonly DateTimeOffset Created = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static Microsoft.Extensions.Options.IOptions<StorageOptions> Wrap(StorageOptions options) =>
        Microsoft.Extensions.Options.Options.Create(options);

    [AzuriteFact]
    public async Task IdempotencyStore_FollowsBeginCompleteReleaseLifecycle()
    {
        var store = new BlobIdempotencyStore(Wrap(AzuriteFixture.NewOptions()));
        var response = new StoredOrderResponse(Guid.NewGuid(), "/api/v1/orders/x");

        var first = await store.TryBeginAsync("key-1", CancellationToken.None);
        var second = await store.TryBeginAsync("key-1", CancellationToken.None);
        await store.CompleteAsync("key-1", response, CancellationToken.None);
        var third = await store.TryBeginAsync("key-1", CancellationToken.None);
        await store.ReleaseAsync("key-1", CancellationToken.None);
        var fourth = await store.TryBeginAsync("key-1", CancellationToken.None);

        Assert.Equal(IdempotencyState.Started, first.State);
        Assert.Equal(IdempotencyState.InProgress, second.State);
        Assert.Null(second.Stored);
        Assert.Equal(IdempotencyState.Completed, third.State);
        Assert.Equal(response, third.Stored);
        Assert.Equal(IdempotencyState.Started, fourth.State);
    }

    [AzuriteFact]
    public async Task IdempotencyStore_ConcurrentBegins_ExactlyOneStarts()
    {
        var store = new BlobIdempotencyStore(Wrap(AzuriteFixture.NewOptions()));

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => store.TryBeginAsync("race", CancellationToken.None)));

        Assert.Equal(1, results.Count(r => r.State == IdempotencyState.Started));
        Assert.Equal(7, results.Count(r => r.State == IdempotencyState.InProgress));
    }

    [AzuriteFact]
    public async Task IdempotencyStore_ReleaseOfUnknownKey_DoesNotThrow()
    {
        var store = new BlobIdempotencyStore(Wrap(AzuriteFixture.NewOptions()));

        await store.ReleaseAsync("never-begun", CancellationToken.None);
    }

    [AzuriteFact]
    public async Task StatusStore_RoundTripsRecord_AndReturnsNullForUnknown()
    {
        var store = new BlobOrderStatusStore(Wrap(AzuriteFixture.NewOptions()));
        var record = new OrderStatusRecord(Guid.NewGuid(), OrderStatus.Processing, "cust", 3, Created, Created.AddMinutes(1));

        await store.SetAsync(record, CancellationToken.None);

        Assert.Equal(record, await store.GetAsync(record.OrderId, CancellationToken.None));
        Assert.Null(await store.GetAsync(Guid.NewGuid(), CancellationToken.None));
    }

    [AzuriteFact]
    public async Task StatusStore_SetOverwrites_AndListReturnsAll()
    {
        var store = new BlobOrderStatusStore(Wrap(AzuriteFixture.NewOptions()));
        var a = new OrderStatusRecord(Guid.NewGuid(), OrderStatus.Accepted, "a", 1, Created, Created);
        var b = new OrderStatusRecord(Guid.NewGuid(), OrderStatus.Accepted, "b", 2, Created, Created);
        await store.SetAsync(a, CancellationToken.None);
        await store.SetAsync(b, CancellationToken.None);
        var aDone = a with { Status = OrderStatus.Completed };
        await store.SetAsync(aDone, CancellationToken.None);

        var all = await store.ListAsync(CancellationToken.None);

        Assert.Equal(2, all.Count);
        Assert.Contains(aDone, all);
        Assert.Contains(b, all);
    }

    [AzuriteFact]
    public async Task StatusStore_DeleteOlderThan_RespectsCutoff()
    {
        var store = new BlobOrderStatusStore(Wrap(AzuriteFixture.NewOptions()));
        await store.SetAsync(new OrderStatusRecord(Guid.NewGuid(), OrderStatus.Completed, "a", 1, Created, Created), CancellationToken.None);
        await store.SetAsync(new OrderStatusRecord(Guid.NewGuid(), OrderStatus.Completed, "b", 1, Created, Created), CancellationToken.None);

        var removedInPast = await store.DeleteOlderThanAsync(DateTimeOffset.UtcNow.AddHours(-1), CancellationToken.None);
        var remaining = (await store.ListAsync(CancellationToken.None)).Count;
        var removedInFuture = await store.DeleteOlderThanAsync(DateTimeOffset.UtcNow.AddHours(1), CancellationToken.None);

        Assert.Equal(0, removedInPast);
        Assert.Equal(2, remaining);
        Assert.Equal(2, removedInFuture);
        Assert.Empty(await store.ListAsync(CancellationToken.None));
    }

    [AzuriteFact]
    public async Task ReplayGuard_AcceptsEventOnce()
    {
        var guard = new BlobWebhookReplayGuard(Wrap(AzuriteFixture.NewOptions()));
        var window = TimeSpan.FromMinutes(5);

        Assert.True(await guard.TryRegisterAsync("evt-1", Created, window, CancellationToken.None));
        Assert.False(await guard.TryRegisterAsync("evt-1", Created, window, CancellationToken.None));
        Assert.True(await guard.TryRegisterAsync("evt-2", Created, window, CancellationToken.None));
    }

    [AzuriteFact]
    public async Task IdempotencyCleaner_RemovesIdempotencyAndReplayBlobsOnly()
    {
        var options = AzuriteFixture.NewOptions();
        var idempotency = new BlobIdempotencyStore(Wrap(options));
        var replay = new BlobWebhookReplayGuard(Wrap(options));
        var statuses = new BlobOrderStatusStore(Wrap(options));
        var cleaner = new BlobIdempotencyCleaner(Wrap(options));
        await idempotency.TryBeginAsync("k", CancellationToken.None);
        await replay.TryRegisterAsync("e", Created, TimeSpan.FromMinutes(5), CancellationToken.None);
        await statuses.SetAsync(new OrderStatusRecord(Guid.NewGuid(), OrderStatus.Accepted, "c", 1, Created, Created), CancellationToken.None);

        var removedInPast = await cleaner.DeleteOlderThanAsync(DateTimeOffset.UtcNow.AddHours(-1), CancellationToken.None);
        var removed = await cleaner.DeleteOlderThanAsync(DateTimeOffset.UtcNow.AddHours(1), CancellationToken.None);

        Assert.Equal(0, removedInPast);
        Assert.Equal(2, removed);
        Assert.Single(await statuses.ListAsync(CancellationToken.None));
        Assert.Equal(IdempotencyState.Started, (await idempotency.TryBeginAsync("k", CancellationToken.None)).State);
    }

    [AzuriteFact]
    public async Task DocumentService_IssuesWritableSas_AndReadsBackContent()
    {
        var service = new BlobDocumentService(Wrap(AzuriteFixture.NewOptions()));
        var id = Guid.NewGuid();

        var sas = await service.CreateUploadSasAsync(id, CancellationToken.None);
        await new BlobClient(sas.UploadUrl).UploadAsync(BinaryData.FromString("hello blob"), overwrite: true);

        await using var stream = await service.OpenReadAsync(id, CancellationToken.None);
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream!, Encoding.UTF8);
        Assert.Equal("hello blob", await reader.ReadToEndAsync());
        Assert.True(sas.ExpiresAt > DateTimeOffset.UtcNow);
        Assert.Contains("sig=", sas.UploadUrl.Query);
    }

    [AzuriteFact]
    public async Task DocumentService_UnknownDocument_ReturnsNull()
    {
        var service = new BlobDocumentService(Wrap(AzuriteFixture.NewOptions()));
        await service.CreateUploadSasAsync(Guid.NewGuid(), CancellationToken.None);

        Assert.Null(await service.OpenReadAsync(Guid.NewGuid(), CancellationToken.None));
    }
}
