using Azure.Storage.Blobs;
using Azure.Storage.Sas;
using HttpTriggersShowcase.Options;
using Microsoft.Extensions.Options;

namespace HttpTriggersShowcase.Services;

public sealed record UploadSas(Uri UploadUrl, DateTimeOffset ExpiresAt);

public interface ISasTokenService
{
    Task<UploadSas> CreateUploadSasAsync(Guid documentId, CancellationToken cancellationToken);
}

public interface IDocumentReader
{
    /// <summary>Returns a forward-only stream, or null if the document does not exist. The caller owns disposal.</summary>
    Task<Stream?> OpenReadAsync(Guid documentId, CancellationToken cancellationToken);
}

public sealed class BlobDocumentService(IOptions<StorageOptions> options) : ISasTokenService, IDocumentReader
{
    private readonly BlobContainerClient _container = new(options.Value.ConnectionString, options.Value.UploadContainer);

    public async Task<UploadSas> CreateUploadSasAsync(Guid documentId, CancellationToken cancellationToken)
    {
        await _container.CreateIfNotExistsAsync(cancellationToken: cancellationToken);

        var expiresAt = DateTimeOffset.UtcNow.AddMinutes(options.Value.SasLifetimeMinutes);
        var sasUri = _container.GetBlobClient(BlobName(documentId))
            .GenerateSasUri(BlobSasPermissions.Create | BlobSasPermissions.Write, expiresAt);
        return new UploadSas(sasUri, expiresAt);
    }

    public async Task<Stream?> OpenReadAsync(Guid documentId, CancellationToken cancellationToken)
    {
        var blob = _container.GetBlobClient(BlobName(documentId));
        if (!await blob.ExistsAsync(cancellationToken))
        {
            return null;
        }

        return await blob.OpenReadAsync(cancellationToken: cancellationToken);
    }

    private static string BlobName(Guid documentId) => documentId.ToString("N");
}
