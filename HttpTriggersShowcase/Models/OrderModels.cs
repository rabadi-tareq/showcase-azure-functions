using System.ComponentModel.DataAnnotations;
using Microsoft.Azure.Functions.Worker;
using Microsoft.AspNetCore.Mvc;

namespace HttpTriggersShowcase.Models;

public sealed class CreateOrderRequest
{
    [Required, StringLength(64)]
    public string? CustomerId { get; set; }

    [Required, MinLength(1)]
    public List<OrderLine>? Lines { get; set; }
}

public sealed class OrderLine
{
    [Required, StringLength(64)]
    public string? Sku { get; set; }

    [Range(1, 1000)]
    public int Quantity { get; set; }
}

public enum OrderStatus
{
    Accepted,
    Processing,
    Completed,
    Failed,
}

public sealed record OrderQueueMessage(
    Guid OrderId,
    string CustomerId,
    IReadOnlyList<OrderLine> Lines,
    DateTimeOffset CreatedAt);

public sealed record OrderAcceptedResponse(Guid OrderId, string StatusUrl);

public sealed record OrderCompletedEvent(Guid OrderId, string CustomerId, DateTimeOffset CompletedAt);

public sealed record OrderStatusRecord(
    Guid OrderId,
    OrderStatus Status,
    string CustomerId,
    int LineCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record OrderStatusDetails(string RequestedBy, string CustomerId, int LineCount, DateTimeOffset CreatedAt);

public sealed record OrderStatusResponse(
    Guid OrderId,
    OrderStatus Status,
    DateTimeOffset UpdatedAt,
    OrderStatusDetails? Details);

/// <summary>
/// Multi-output result: the HTTP response plus an optional queue message.
/// A null <see cref="Message"/> tells the host to skip enqueueing (early exits and replays).
/// </summary>
public sealed class CreateOrderMultiOutput
{
    [QueueOutput("orders-ingest", Connection = "AzureWebJobsStorage")]
    public OrderQueueMessage? Message { get; set; }

    [HttpResult]
    public IActionResult Response { get; set; } = default!;
}
