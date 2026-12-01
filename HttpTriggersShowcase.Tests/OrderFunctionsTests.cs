using System.Text;
using HttpTriggersShowcase.Functions;
using HttpTriggersShowcase.Models;
using HttpTriggersShowcase.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

namespace HttpTriggersShowcase.Tests;

public class OrderFunctionsTests
{
    private const string ValidBody = """{"customerId":"c-1","lines":[{"sku":"A1","quantity":2}]}""";

    private sealed class StubGateway(bool approve = true) : IExternalGatewayClient
    {
        public Task<bool> PreCheckAsync(string reference, CancellationToken cancellationToken) => Task.FromResult(approve);
    }

    private static (OrderFunctions Functions, InMemoryIdempotencyStore Idempotency, InMemoryOrderStatusStore Statuses) Create(bool approve = true)
    {
        var idempotency = new InMemoryIdempotencyStore();
        var statuses = new InMemoryOrderStatusStore();
        return (new OrderFunctions(idempotency, statuses, new StubGateway(approve), NullLogger<OrderFunctions>.Instance), idempotency, statuses);
    }

    private static HttpRequest Request(string? body, string? idempotencyKey = "key-1")
    {
        var context = new DefaultHttpContext();
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body ?? string.Empty));
        if (idempotencyKey is not null)
        {
            context.Request.Headers[OrderFunctions.IdempotencyHeader] = idempotencyKey;
        }

        return context.Request;
    }

    private static int StatusOf(IActionResult result) => result switch
    {
        ObjectResult o => o.StatusCode ?? 200,
        StatusCodeResult s => s.StatusCode,
        _ => 0,
    };

    [Fact]
    public async Task CreateOrder_ReturnsAcceptedWithLocationAndQueuesMessage()
    {
        var (functions, _, statuses) = Create();

        var output = await functions.CreateOrder(Request(ValidBody), CancellationToken.None);

        var accepted = Assert.IsType<AcceptedResult>(output.Response);
        Assert.NotNull(output.Message);
        Assert.Equal($"/api/v1/orders/{output.Message.OrderId}/status", accepted.Location);
        Assert.NotNull(await statuses.GetAsync(output.Message.OrderId, CancellationToken.None));
    }

    [Fact]
    public async Task CreateOrder_WithoutIdempotencyKey_Returns400AndNoMessage()
    {
        var (functions, _, _) = Create();

        var output = await functions.CreateOrder(Request(ValidBody, idempotencyKey: null), CancellationToken.None);

        Assert.Equal(400, StatusOf(output.Response));
        Assert.Null(output.Message);
    }

    [Fact]
    public async Task CreateOrder_InvalidBody_ReturnsValidationProblem()
    {
        var (functions, _, _) = Create();

        var output = await functions.CreateOrder(
            Request("""{"customerId":"c-1","lines":[{"sku":"A1","quantity":0}]}"""), CancellationToken.None);

        var bad = Assert.IsType<BadRequestObjectResult>(output.Response);
        var problem = Assert.IsType<ValidationProblemDetails>(bad.Value);
        Assert.Contains("lines[0].Quantity", problem.Errors.Keys);
        Assert.Null(output.Message);
    }

    [Fact]
    public async Task CreateOrder_WhenKeyInProgress_Returns409()
    {
        var (functions, idempotency, _) = Create();
        await idempotency.TryBeginAsync("key-1", CancellationToken.None);

        var output = await functions.CreateOrder(Request(ValidBody), CancellationToken.None);

        Assert.Equal(409, StatusOf(output.Response));
        Assert.Null(output.Message);
    }

    [Fact]
    public async Task CreateOrder_WhenKeyCompleted_ReplaysWithoutQueueing()
    {
        var (functions, _, _) = Create();
        var first = await functions.CreateOrder(Request(ValidBody), CancellationToken.None);

        var second = await functions.CreateOrder(Request(ValidBody), CancellationToken.None);

        Assert.Null(second.Message);
        Assert.Equal(
            Assert.IsType<AcceptedResult>(first.Response).Location,
            Assert.IsType<AcceptedResult>(second.Response).Location);
    }

    [Fact]
    public async Task CreateOrder_WhenPreCheckRejects_ReleasesKey()
    {
        var (functions, idempotency, _) = Create(approve: false);

        var output = await functions.CreateOrder(Request(ValidBody), CancellationToken.None);

        Assert.Equal(422, StatusOf(output.Response));
        var retry = await idempotency.TryBeginAsync("key-1", CancellationToken.None);
        Assert.Equal(IdempotencyState.Started, retry.State);
    }

    [Fact]
    public async Task IdempotencyStore_ConcurrentBegin_AllowsExactlyOneWinner()
    {
        var store = new InMemoryIdempotencyStore();

        var results = await Task.WhenAll(Enumerable.Range(0, 50)
            .Select(_ => Task.Run(() => store.TryBeginAsync("same-key", CancellationToken.None))));

        Assert.Equal(1, results.Count(r => r.State == IdempotencyState.Started));
    }

    [Fact]
    public async Task GetOrderStatus_WithoutPrincipal_Returns401()
    {
        var (functions, _, _) = Create();
        var context = new DefaultHttpContext();

        var result = await functions.GetOrderStatus(context.Request, Guid.NewGuid(), CancellationToken.None);

        Assert.Equal(401, StatusOf(result));
    }

    [Fact]
    public async Task GetOrderStatus_WithPrincipalAndDetails_ReturnsCaller()
    {
        var (functions, _, statuses) = Create();
        var orderId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        await statuses.SetAsync(new OrderStatusRecord(orderId, OrderStatus.Accepted, "c-1", 1, now, now), CancellationToken.None);

        var principalJson = """{"auth_typ":"aad","name_typ":"name","role_typ":"roles","claims":[{"typ":"name","val":"Ada"}]}""";
        var context = new DefaultHttpContext();
        context.Request.Headers["X-MS-CLIENT-PRINCIPAL"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(principalJson));
        context.Request.QueryString = new QueryString("?includeDetails=true");

        var result = await functions.GetOrderStatus(context.Request, orderId, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var response = Assert.IsType<OrderStatusResponse>(ok.Value);
        Assert.Equal("Ada", response.Details?.RequestedBy);
    }
}
