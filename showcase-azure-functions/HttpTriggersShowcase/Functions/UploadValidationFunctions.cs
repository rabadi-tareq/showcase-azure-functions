using Azure.Messaging;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using HttpTriggersShowcase.Models;
using HttpTriggersShowcase.Options;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HttpTriggersShowcase.Functions;

/// <summary>
/// Post-upload checks. The SAS upload bypasses the API, so size and content type are only enforced here.
/// A violating blob is deleted. Both triggers run the same idempotent check; use whichever fits the environment
/// (the blob trigger polls and works on Azurite; the Event Grid trigger needs a BlobCreated event subscription in Azure).
/// </summary>
public sealed class UploadValidationFunctions(IOptions<StorageOptions> options, ILogger<UploadValidationFunctions> logger)
{
    [Function("ValidateUploadedBlob")]
    public async Task OnBlobUploaded(
        [BlobTrigger("%Storage__UploadContainer%/{name}", Connection = "AzureWebJobsStorage")] BlobClient blob,
        string name,
        CancellationToken cancellationToken) =>
        await ValidateAsync(blob, name, cancellationToken);

    [Function("ValidateUploadedBlobFromEvent")]
    public async Task OnBlobCreatedEvent(
        [EventGridTrigger] CloudEvent cloudEvent,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(cloudEvent.Type, "Microsoft.Storage.BlobCreated", StringComparison.OrdinalIgnoreCase)
            || !Uri.TryCreate(cloudEvent.Subject is null ? null : cloudEvent.Data?.ToObjectFromJson<BlobCreatedData>()?.Url, UriKind.Absolute, out var url))
        {
            return;
        }

        var container = new BlobContainerClient(options.Value.ConnectionString, options.Value.UploadContainer);
        var name = Path.GetFileName(url.AbsolutePath);
        await ValidateAsync(container.GetBlobClient(name), name, cancellationToken);
    }

    private async Task ValidateAsync(BlobClient blob, string name, CancellationToken cancellationToken)
    {
        BlobProperties properties;
        try
        {
            properties = (await blob.GetPropertiesAsync(cancellationToken: cancellationToken)).Value;
        }
        catch (Azure.RequestFailedException ex) when (ex.Status == 404)
        {
            return;
        }

        var contentType = properties.ContentType ?? string.Empty;
        var reason = properties.ContentLength > DocumentPolicy.MaxSizeBytes
            ? "exceeds the maximum size"
            : !DocumentPolicy.AllowedContentTypes.Contains(contentType)
                ? $"has a disallowed content type '{contentType}'"
                : null;

        if (reason is null)
        {
            logger.LogInformation("Upload {Blob} accepted ({Length} bytes, {ContentType}).", name, properties.ContentLength, contentType);
            return;
        }

        await blob.DeleteIfExistsAsync(cancellationToken: cancellationToken);
        logger.LogWarning("Upload {Blob} deleted: it {Reason}.", name, reason);
    }

    private sealed record BlobCreatedData(string? Url);
}
