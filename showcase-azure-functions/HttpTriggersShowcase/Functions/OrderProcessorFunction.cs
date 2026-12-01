using HttpTriggersShowcase.Models;
using HttpTriggersShowcase.Services;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace HttpTriggersShowcase.Functions;

/// <summary>Background consumer for the orders-ingest queue; simulates work so status polling has something to observe.</summary>
public sealed class OrderProcessorFunction(IOrderStatusStore statuses, ILogger<OrderProcessorFunction> logger)
{
    [Function("ProcessOrder")]
    [QueueOutput("order-events", Connection = "AzureWebJobsStorage")]
    public async Task<OrderCompletedEvent?> Run(
        [QueueTrigger("orders-ingest", Connection = "AzureWebJobsStorage")] OrderQueueMessage message,
        CancellationToken cancellationToken)
    {
        var record = await statuses.GetAsync(message.OrderId, cancellationToken)
            ?? new OrderStatusRecord(message.OrderId, OrderStatus.Accepted, message.CustomerId, message.Lines.Count, message.CreatedAt, message.CreatedAt);

        if (record.Status == OrderStatus.Failed)
        {
            logger.LogInformation("Order {OrderId} was cancelled; skipping processing.", message.OrderId);
            return null;
        }

        await statuses.SetAsync(record with { Status = OrderStatus.Processing, UpdatedAt = DateTimeOffset.UtcNow }, cancellationToken);
        await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);

        var latest = await statuses.GetAsync(message.OrderId, cancellationToken) ?? record;
        if (latest.Status == OrderStatus.Failed)
        {
            logger.LogInformation("Order {OrderId} was cancelled during processing; not completing.", message.OrderId);
            return null;
        }

        await statuses.SetAsync(latest with { Status = OrderStatus.Completed, UpdatedAt = DateTimeOffset.UtcNow }, cancellationToken);

        logger.LogInformation("Order {OrderId} processed.", message.OrderId);
        return new OrderCompletedEvent(message.OrderId, message.CustomerId, DateTimeOffset.UtcNow);
    }
}
