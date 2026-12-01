using System.Security.Cryptography;
using System.Text;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using HttpTriggersShowcase.Options;
using Microsoft.Extensions.Options;

namespace HttpTriggersShowcase.Services;

/// <summary>Multi-instance replay guard: the first instance to create the event blob wins (If-None-Match: *).</summary>
public sealed class BlobWebhookReplayGuard(IOptions<StorageOptions> options) : IWebhookReplayGuard
{
    private readonly BlobContainerClient _container = BlobStateJson.Container(options.Value);

    public async Task<bool> TryRegisterAsync(string eventId, DateTimeOffset now, TimeSpan window, CancellationToken cancellationToken)
    {
        var name = "replay/" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(eventId)));
        try
        {
            await _container.GetBlobClient(name).UploadAsync(
                BinaryData.FromString(now.ToString("O")),
                new BlobUploadOptions { Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All } },
                cancellationToken);
            return true;
        }
        catch (RequestFailedException ex) when (ex.Status is 409 or 412)
        {
            return false;
        }
    }
}
