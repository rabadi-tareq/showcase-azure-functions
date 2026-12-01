using HttpTriggersShowcase.Models;
using HttpTriggersShowcase.Options;
using HttpTriggersShowcase.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HttpTriggersShowcase.Functions;

public sealed class WebhookFunctions(
    IOptions<WebhookOptions> options,
    ILogger<WebhookFunctions> logger,
    IWebhookReplayGuard? replayGuard = null)
{
    private const int MaxBodyBytes = 1024 * 1024;

    /// <summary>
    /// Endpoint 3: Anonymous at the Functions level; callers authenticate with an HMAC signature.
    /// The raw bytes are read and verified before any JSON deserialization.
    /// </summary>
    [Function("ReceiveWebhook")]
    public async Task<IActionResult> Receive(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "webhooks/events")] HttpRequest req,
        CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await req.Body.CopyToAsync(buffer, cancellationToken);
        if (buffer.Length > MaxBodyBytes)
        {
            return new StatusCodeResult(StatusCodes.Status413PayloadTooLarge);
        }

        var rawBody = buffer.ToArray();
        var signature = req.Headers[options.Value.SignatureHeader].FirstOrDefault();
        var settings = options.Value;
        var now = DateTimeOffset.UtcNow;
        var signedBytes = rawBody;
        if (settings.RequireTimestamp)
        {
            var timestamp = req.Headers[settings.TimestampHeader].FirstOrDefault();
            if (!long.TryParse(timestamp, out var seconds)
                || Math.Abs((now - DateTimeOffset.FromUnixTimeSeconds(seconds)).TotalSeconds) > settings.ToleranceSeconds)
            {
                logger.LogWarning("Webhook rejected: missing or stale timestamp.");
                return new UnauthorizedResult();
            }

            signedBytes = System.Text.Encoding.UTF8.GetBytes(timestamp + ".").Concat(rawBody).ToArray();
        }

        if (!WebhookSignature.IsValid(settings.Secret, signedBytes, signature))
        {
            logger.LogWarning("Webhook rejected: invalid signature.");
            return new UnauthorizedResult();
        }

        WebhookEvent? webhookEvent;
        try
        {
            webhookEvent = System.Text.Json.JsonSerializer.Deserialize<WebhookEvent>(rawBody, WebJson);
        }
        catch (System.Text.Json.JsonException)
        {
            webhookEvent = null;
        }

        if (webhookEvent is null)
        {
            return new BadRequestObjectResult(new ProblemDetails { Status = 400, Title = "Invalid event payload." });
        }

        if (settings.RequireTimestamp && replayGuard is not null
            && !await replayGuard.TryRegisterAsync(webhookEvent.Id, now, TimeSpan.FromSeconds(settings.ToleranceSeconds * 2), cancellationToken))
        {
            return new ConflictObjectResult(new ProblemDetails { Status = 409, Title = "Duplicate event." });
        }

        logger.LogInformation("Webhook event {EventId} of type {EventType} received.", webhookEvent.Id, webhookEvent.Type);
        return new OkObjectResult(new { received = true, id = webhookEvent.Id });
    }

    private static readonly System.Text.Json.JsonSerializerOptions WebJson = new(System.Text.Json.JsonSerializerDefaults.Web);
}
