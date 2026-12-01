using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace HttpTriggersShowcase.Models;

public sealed record WebhookEvent(string Id, string Type, JsonElement? Payload);

public sealed class DocumentUploadRequest
{
    [Required, StringLength(255)]
    public string? FileName { get; set; }

    [Required]
    public string? ContentType { get; set; }

    [Range(1, long.MaxValue)]
    public long SizeBytes { get; set; }
}

public sealed record DocumentUploadResponse(Guid DocumentId, Uri UploadUrl, DateTimeOffset ExpiresAt);

public static class DocumentPolicy
{
    public const long MaxSizeBytes = 500L * 1024 * 1024;

    public static readonly IReadOnlySet<string> AllowedContentTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "application/pdf",
        "image/png",
        "image/jpeg",
        "text/csv",
        "application/zip",
    };
}
