using System.Text.Json;
using HttpTriggersShowcase.Models;
using HttpTriggersShowcase.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace HttpTriggersShowcase.Functions;

/// <summary>Delivers order-completed events to the subscriber. A thrown error makes the queue retry, then poison.</summary>
public sealed class OutboundWebhookFunction(IOutboundWebhookClient client)
{
    [Function("DeliverOrderEvent")]
    public Task Run(
        [QueueTrigger("order-events", Connection = "AzureWebJobsStorage")] OrderCompletedEvent message,
        CancellationToken cancellationToken) =>
        client.SendAsync(
            $"order-completed-{message.OrderId:N}",
            "order.completed",
            new { message.OrderId, message.CustomerId, message.CompletedAt },
            cancellationToken);
}

public sealed class OrderStreamFunctions(IOrderStatusStore statuses)
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(2);

    /// <summary>
    /// GET /orders/{id}/events: Server-Sent Events. Sends the current status, then each change, and closes on a
    /// terminal status or after two minutes. Clients reconnect with EventSource.
    /// </summary>
    [Function("StreamOrderEvents")]
    public async Task Stream(
        [HttpTrigger(AuthorizationLevel.Function, "get", Route = "orders/{id:guid}/events")] HttpRequest req,
        Guid id,
        CancellationToken cancellationToken)
    {
        var response = req.HttpContext.Response;
        var first = await statuses.GetAsync(id, cancellationToken);
        if (first is null)
        {
            response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";
        response.Headers["X-Accel-Buffering"] = "no";

        var deadline = DateTimeOffset.UtcNow + MaxDuration;
        OrderStatus? last = null;
        var current = first;
        try
        {
            while (!cancellationToken.IsCancellationRequested && DateTimeOffset.UtcNow < deadline)
            {
                if (current is not null && current.Status != last)
                {
                    last = current.Status;
                    var data = JsonSerializer.Serialize(new { orderId = current.OrderId, status = current.Status.ToString().ToLowerInvariant(), updatedAt = current.UpdatedAt });
                    await response.WriteAsync($"event: status\ndata: {data}\n\n", cancellationToken);
                    await response.Body.FlushAsync(cancellationToken);

                    if (current.Status is OrderStatus.Completed or OrderStatus.Failed)
                    {
                        return;
                    }
                }

                await Task.Delay(PollInterval, cancellationToken);
                current = await statuses.GetAsync(id, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
