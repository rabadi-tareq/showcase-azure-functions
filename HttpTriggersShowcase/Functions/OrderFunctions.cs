using HttpTriggersShowcase.Models;
using HttpTriggersShowcase.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace HttpTriggersShowcase.Functions;

public sealed class OrderFunctions(
    IIdempotencyStore idempotency,
    IOrderStatusStore statuses,
    IExternalGatewayClient gateway,
    ILogger<OrderFunctions> logger)
{
    public const string IdempotencyHeader = "Idempotency-Key";
    public const string ReplayHeader = "Idempotent-Replayed";

    /// <summary>Endpoint 1: accepts an order, enqueues it, and returns 202 + Location (async request-reply).</summary>
    [Function("CreateOrder")]
    public async Task<CreateOrderMultiOutput> CreateOrder(
        [HttpTrigger(AuthorizationLevel.Function, "post", Route = "orders")] HttpRequest req,
        CancellationToken cancellationToken)
    {
        var key = req.Headers[IdempotencyHeader].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(key))
        {
            return Reject(Problem(StatusCodes.Status400BadRequest, $"The {IdempotencyHeader} header is required."));
        }

        if (!req.HasJsonContentType())
        {
            return Reject(Problem(StatusCodes.Status415UnsupportedMediaType, "Content-Type must be application/json."));
        }

        var body = await req.ReadFromJsonAsync<CreateOrderRequest>(cancellationToken);
        var errors = body is null
            ? new Dictionary<string, string[]> { ["body"] = ["A request body is required."] }
            : RequestValidator.Validate(body);

        if (body?.Lines is not null)
        {
            for (var i = 0; i < body.Lines.Count; i++)
            {
                foreach (var (name, messages) in RequestValidator.Validate(body.Lines[i], $"lines[{i}]."))
                {
                    errors[name] = messages;
                }
            }
        }

        if (errors.Count > 0)
        {
            return Reject(new BadRequestObjectResult(new ValidationProblemDetails(errors)));
        }

        var begin = await idempotency.TryBeginAsync(key, cancellationToken);
        switch (begin.State)
        {
            case IdempotencyState.InProgress:
                return Reject(Problem(StatusCodes.Status409Conflict, "A request with this Idempotency-Key is still in progress."));
            case IdempotencyState.Completed:
                req.HttpContext.Response.Headers[ReplayHeader] = "true";
                return Reject(Accepted(begin.Stored!));
        }

        var completed = false;
        try
        {
            if (!await gateway.PreCheckAsync(body!.CustomerId!, cancellationToken))
            {
                return Reject(Problem(StatusCodes.Status422UnprocessableEntity, "The order was rejected by the pre-check."));
            }

            var orderId = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            var stored = new StoredOrderResponse(orderId, string.Format(StatusRouteFormat, orderId));

            await statuses.SetAsync(
                new OrderStatusRecord(orderId, OrderStatus.Accepted, body.CustomerId!, body.Lines!.Count, now, now),
                cancellationToken);
            await idempotency.CompleteAsync(key, stored, cancellationToken);
            completed = true;

            logger.LogInformation("Order {OrderId} accepted and queued.", orderId);

            return new CreateOrderMultiOutput
            {
                Message = new OrderQueueMessage(orderId, body.CustomerId!, body.Lines, now),
                Response = Accepted(stored),
            };
        }
        finally
        {
            if (!completed)
            {
                await idempotency.ReleaseAsync(key, CancellationToken.None);
            }
        }
    }

    /// <summary>
    /// Endpoint 2: status polling. Anonymous at the Functions level on purpose: user authentication is
    /// delegated to Entra ID Easy Auth or API Management, which pass the identity in X-MS-CLIENT-PRINCIPAL.
    /// </summary>
    [Function("GetOrderStatus")]
    public async Task<IActionResult> GetOrderStatus(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "orders/{id:guid}/status")] HttpRequest req,
        Guid id,
        CancellationToken cancellationToken)
    {
        if (!ClientPrincipal.TryParse(req.Headers["X-MS-CLIENT-PRINCIPAL"].FirstOrDefault(), out var principal))
        {
            return Problem(StatusCodes.Status401Unauthorized, "A valid X-MS-CLIENT-PRINCIPAL header is required.");
        }

        var record = await statuses.GetAsync(id, cancellationToken);
        if (record is null)
        {
            return Problem(StatusCodes.Status404NotFound, "Order not found.");
        }

        var includeDetails = bool.TryParse(req.Query["includeDetails"], out var flag) && flag;
        var details = includeDetails
            ? new OrderStatusDetails(principal!.DisplayName, record.CustomerId, record.LineCount, record.CreatedAt)
            : null;

        return new OkObjectResult(new OrderStatusResponse(record.OrderId, record.Status, record.UpdatedAt, details));
    }

    public static string StatusRouteFormat => "/api/v1/orders/{0}/status";

    private static CreateOrderMultiOutput Reject(IActionResult response) => new() { Message = null, Response = response };

    private static AcceptedResult Accepted(StoredOrderResponse stored) =>
        new(stored.Location, new OrderAcceptedResponse(stored.OrderId, stored.Location));

    private static ObjectResult Problem(int status, string title) =>
        new(new ProblemDetails { Status = status, Title = title }) { StatusCode = status };
}
