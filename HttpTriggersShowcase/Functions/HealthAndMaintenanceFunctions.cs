using Azure.Storage.Blobs;
using HttpTriggersShowcase.Options;
using HttpTriggersShowcase.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HttpTriggersShowcase.Functions;

public sealed class HealthFunctions(IOptions<StorageOptions> options)
{
    /// <summary>Anonymous liveness/readiness probe. Readiness checks that blob storage is reachable.</summary>
    [Function("Health")]
    public async Task<IActionResult> Get(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "health")] HttpRequest req,
        CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            var container = new BlobContainerClient(options.Value.ConnectionString, options.Value.UploadContainer);
            await container.CreateIfNotExistsAsync(cancellationToken: timeout.Token);
            return new OkObjectResult(new { status = "healthy", storage = "reachable" });
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return new ObjectResult(new { status = "unhealthy", storage = "unreachable" })
            {
                StatusCode = StatusCodes.Status503ServiceUnavailable,
            };
        }
    }
}

public sealed class MaintenanceFunctions(
    IOrderStatusStore statuses,
    IIdempotencyCleaner idempotency,
    ILogger<MaintenanceFunctions> logger)
{
    private static readonly TimeSpan Retention = TimeSpan.FromHours(24);

    /// <summary>Hourly purge of expired idempotency keys and old order status records.</summary>
    [Function("CleanupExpiredState")]
    public async Task Run([TimerTrigger("0 0 * * * *")] TimerInfo timer, CancellationToken cancellationToken)
    {
        var cutoff = DateTimeOffset.UtcNow - Retention;
        var keys = await idempotency.DeleteOlderThanAsync(cutoff, cancellationToken);
        var records = await statuses.DeleteOlderThanAsync(cutoff, cancellationToken);
        logger.LogInformation("Cleanup removed {Keys} idempotency keys and {Records} status records.", keys, records);
    }
}
