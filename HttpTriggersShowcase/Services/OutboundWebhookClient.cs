using System.Text;
using System.Text.Json;
using HttpTriggersShowcase.Models;
using HttpTriggersShowcase.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HttpTriggersShowcase.Services;

public interface IOutboundWebhookClient
{
    /// <summary>Sends a signed event. Throws on non-success so the caller (queue retry) can retry.</summary>
    Task SendAsync(string eventId, string type, object payload, CancellationToken cancellationToken);
}

/// <summary>Posts events signed as HMAC-SHA256 over "timestamp.body", matching the inbound replay-protected format.</summary>
public sealed class OutboundWebhookClient(
    HttpClient client,
    IOptions<OutboundWebhookOptions> options,
    ILogger<OutboundWebhookClient> logger) : IOutboundWebhookClient
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task SendAsync(string eventId, string type, object payload, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (string.IsNullOrWhiteSpace(settings.TargetUrl))
        {
            return;
        }

        var body = JsonSerializer.SerializeToUtf8Bytes(new { id = eventId, type, payload }, Json);
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var signature = WebhookSignature.Compute(settings.Secret, Encoding.UTF8.GetBytes(timestamp + ".").Concat(body).ToArray());

        using var request = new HttpRequestMessage(HttpMethod.Post, settings.TargetUrl) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new("application/json");
        request.Headers.Add(settings.TimestampHeader, timestamp);
        request.Headers.Add(settings.SignatureHeader, signature);

        using var response = await client.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        logger.LogInformation("Outbound webhook {EventId} delivered with status {Status}.", eventId, (int)response.StatusCode);
    }
}
