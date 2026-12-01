using System.Security.Cryptography;
using System.Text;
using HttpTriggersShowcase.Models;
using HttpTriggersShowcase.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace HttpTriggersShowcase.Functions;

public sealed class OrderQueryFunctions(IOrderStatusStore statuses)
{
    private const int MaxPageSize = 100;

    /// <summary>
    /// GET /orders?status=&amp;customerId=&amp;sort=&amp;limit=&amp;cursor= : filtered, sorted, cursor-paged list with a Link header.
    /// The cursor is the last order id of the previous page in the sorted sequence.
    /// </summary>
    [Function("ListOrders")]
    public async Task<IActionResult> List(
        [HttpTrigger(AuthorizationLevel.Function, "get", Route = "orders")] HttpRequest req,
        CancellationToken cancellationToken)
    {
        var query = req.Query;
        var limit = int.TryParse(query["limit"], out var l) ? Math.Clamp(l, 1, MaxPageSize) : 20;
        var descending = !string.Equals(query["sort"], "createdAt", StringComparison.OrdinalIgnoreCase);

        IEnumerable<OrderStatusRecord> items = await statuses.ListAsync(cancellationToken);
        if (Enum.TryParse<OrderStatus>(query["status"], true, out var status))
        {
            items = items.Where(o => o.Status == status);
        }

        if (!string.IsNullOrWhiteSpace(query["customerId"]))
        {
            var customer = query["customerId"].ToString();
            items = items.Where(o => string.Equals(o.CustomerId, customer, StringComparison.Ordinal));
        }

        var ordered = (descending
            ? items.OrderByDescending(o => o.CreatedAt).ThenBy(o => o.OrderId)
            : items.OrderBy(o => o.CreatedAt).ThenBy(o => o.OrderId)).ToList();

        var start = 0;
        if (Guid.TryParse(query["cursor"], out var cursor))
        {
            var index = ordered.FindIndex(o => o.OrderId == cursor);
            if (index < 0)
            {
                return new BadRequestObjectResult(new ProblemDetails { Status = 400, Title = "Unknown cursor." });
            }

            start = index + 1;
        }

        var page = ordered.Skip(start).Take(limit).ToList();
        if (start + page.Count < ordered.Count && page.Count > 0)
        {
            var next = QueryString.Create(req.Query
                .Where(p => p.Key != "cursor")
                .Select(p => KeyValuePair.Create(p.Key, (string?)p.Value.ToString()))
                .Append(KeyValuePair.Create("cursor", (string?)page[^1].OrderId.ToString())));
            req.HttpContext.Response.Headers.Append("Link", $"<{req.Path}{next}>; rel=\"next\"");
        }

        return new OkObjectResult(new
        {
            items = page.Select(o => new { o.OrderId, o.Status, o.CustomerId, o.LineCount, o.CreatedAt, o.UpdatedAt }),
            count = page.Count,
        });
    }

    /// <summary>GET /orders/{id}: strong ETag from the record; If-None-Match returns 304.</summary>
    [Function("GetOrder")]
    public async Task<IActionResult> Get(
        [HttpTrigger(AuthorizationLevel.Function, "get", Route = "orders/{id:guid}")] HttpRequest req,
        Guid id,
        CancellationToken cancellationToken)
    {
        var record = await statuses.GetAsync(id, cancellationToken);
        if (record is null)
        {
            return new NotFoundObjectResult(new ProblemDetails { Status = 404, Title = "Order not found." });
        }

        var etag = ETagOf(record);
        req.HttpContext.Response.Headers.ETag = etag;
        if (req.Headers.IfNoneMatch.Any(v => v == etag || v == "*"))
        {
            return new StatusCodeResult(StatusCodes.Status304NotModified);
        }

        return new OkObjectResult(record);
    }

    /// <summary>PATCH /orders/{id}: JSON merge patch on customerId, guarded by If-Match (412 on stale ETag, 428 if missing).</summary>
    [Function("PatchOrder")]
    public async Task<IActionResult> Patch(
        [HttpTrigger(AuthorizationLevel.Function, "patch", Route = "orders/{id:guid}")] HttpRequest req,
        Guid id,
        CancellationToken cancellationToken)
    {
        var record = await statuses.GetAsync(id, cancellationToken);
        if (record is null)
        {
            return new NotFoundObjectResult(new ProblemDetails { Status = 404, Title = "Order not found." });
        }

        var ifMatch = req.Headers.IfMatch.FirstOrDefault();
        if (string.IsNullOrEmpty(ifMatch))
        {
            return new ObjectResult(new ProblemDetails { Status = 428, Title = "If-Match header is required." }) { StatusCode = 428 };
        }

        if (ifMatch != ETagOf(record))
        {
            return new ObjectResult(new ProblemDetails { Status = 412, Title = "Order was modified." }) { StatusCode = 412 };
        }

        if (record.Status is OrderStatus.Completed or OrderStatus.Failed)
        {
            return new ConflictObjectResult(new ProblemDetails { Status = 409, Title = "Order is no longer editable." });
        }

        System.Text.Json.JsonElement patch;
        try
        {
            patch = await System.Text.Json.JsonSerializer.DeserializeAsync<System.Text.Json.JsonElement>(req.Body, cancellationToken: cancellationToken);
        }
        catch (System.Text.Json.JsonException)
        {
            return new BadRequestObjectResult(new ProblemDetails { Status = 400, Title = "Invalid JSON." });
        }

        if (patch.ValueKind != System.Text.Json.JsonValueKind.Object)
        {
            return new BadRequestObjectResult(new ProblemDetails { Status = 400, Title = "Patch must be a JSON object." });
        }

        var updated = record;
        if (patch.TryGetProperty("customerId", out var customer))
        {
            if (customer.ValueKind != System.Text.Json.JsonValueKind.String
                || string.IsNullOrWhiteSpace(customer.GetString())
                || customer.GetString()!.Length > 64)
            {
                return new BadRequestObjectResult(new ProblemDetails { Status = 400, Title = "customerId must be 1-64 characters." });
            }

            updated = updated with { CustomerId = customer.GetString()!, UpdatedAt = DateTimeOffset.UtcNow };
        }

        await statuses.SetAsync(updated, cancellationToken);
        req.HttpContext.Response.Headers.ETag = ETagOf(updated);
        return new OkObjectResult(updated);
    }

    /// <summary>DELETE /orders/{id}: cancels an order that has not finished; 409 for completed orders.</summary>
    [Function("CancelOrder")]
    public async Task<IActionResult> Cancel(
        [HttpTrigger(AuthorizationLevel.Function, "delete", Route = "orders/{id:guid}")] HttpRequest req,
        Guid id,
        CancellationToken cancellationToken)
    {
        var record = await statuses.GetAsync(id, cancellationToken);
        if (record is null)
        {
            return new NotFoundObjectResult(new ProblemDetails { Status = 404, Title = "Order not found." });
        }

        if (record.Status == OrderStatus.Completed)
        {
            return new ConflictObjectResult(new ProblemDetails { Status = 409, Title = "Completed orders cannot be cancelled." });
        }

        if (record.Status != OrderStatus.Failed)
        {
            await statuses.SetAsync(record with { Status = OrderStatus.Failed, UpdatedAt = DateTimeOffset.UtcNow }, cancellationToken);
        }

        return new NoContentResult();
    }

    public static string ETagOf(OrderStatusRecord r)
    {
        var raw = $"{r.OrderId}|{r.Status}|{r.CustomerId}|{r.LineCount}|{r.UpdatedAt.UtcTicks}";
        return "\"" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..16] + "\"";
    }
}

public sealed class OrderDeadLetterFunction(IOrderStatusStore statuses, ILogger<OrderDeadLetterFunction> logger)
{
    /// <summary>Messages that failed 5 times land in the poison queue; mark the order Failed so clients stop polling.</summary>
    [Function("HandlePoisonOrder")]
    public async Task Run(
        [QueueTrigger("orders-ingest-poison", Connection = "AzureWebJobsStorage")] OrderQueueMessage message,
        CancellationToken cancellationToken)
    {
        var record = await statuses.GetAsync(message.OrderId, cancellationToken)
            ?? new OrderStatusRecord(message.OrderId, OrderStatus.Failed, message.CustomerId, message.Lines.Count, message.CreatedAt, message.CreatedAt);

        await statuses.SetAsync(record with { Status = OrderStatus.Failed, UpdatedAt = DateTimeOffset.UtcNow }, cancellationToken);
        logger.LogError("Order {OrderId} moved to Failed after poison-queue delivery.", message.OrderId);
    }
}
