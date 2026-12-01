using System.ComponentModel.DataAnnotations;

namespace HttpTriggersShowcase.Options;

public sealed class WebhookOptions
{
    public const string SectionName = "Webhook";

    [Required, MinLength(16)]
    public string Secret { get; set; } = string.Empty;

    [Required]
    public string SignatureHeader { get; set; } = "X-Webhook-Signature";

    /// <summary>When true, callers must send a signed timestamp and each event id is accepted once.</summary>
    public bool RequireTimestamp { get; set; }

    public string TimestampHeader { get; set; } = "X-Webhook-Timestamp";

    [Range(30, 3600)]
    public int ToleranceSeconds { get; set; } = 300;
}

public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    [Required]
    public string ConnectionString { get; set; } = string.Empty;

    [Required]
    public string UploadContainer { get; set; } = "uploads";

    [Required]
    public string StateContainer { get; set; } = "app-state";

    /// <summary>"InMemory" (local default) or "Blob" (durable, multi-instance).</summary>
    [Required]
    public string StateStore { get; set; } = "InMemory";

    [Range(1, 60)]
    public int SasLifetimeMinutes { get; set; } = 10;
}

public sealed class RateLimitOptions
{
    public const string SectionName = "RateLimit";

    /// <summary>Requests per caller per minute per instance. 0 disables the limiter.</summary>
    [Range(0, 100000)]
    public int PermitsPerMinute { get; set; } = 120;
}

public sealed class OutboundWebhookOptions
{
    public const string SectionName = "OutboundWebhook";

    /// <summary>Subscriber endpoint. Empty disables outbound notifications.</summary>
    public string TargetUrl { get; set; } = string.Empty;

    public string Secret { get; set; } = string.Empty;

    public string SignatureHeader { get; set; } = "X-Webhook-Signature";

    public string TimestampHeader { get; set; } = "X-Webhook-Timestamp";
}

public sealed class ExternalGatewayOptions
{
    public const string SectionName = "ExternalGateway";

    public bool Enabled { get; set; }

    [Required, Url]
    public string BaseUrl { get; set; } = string.Empty;

    [Range(1, 30)]
    public int TimeoutSeconds { get; set; } = 5;
}
