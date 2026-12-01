using System.Text;
using HttpTriggersShowcase.Functions;
using HttpTriggersShowcase.Models;
using HttpTriggersShowcase.Options;
using HttpTriggersShowcase.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

namespace HttpTriggersShowcase.Tests;

public class OrderQueryFunctionsTests
{
    private static readonly DateTimeOffset Start = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static async Task<(OrderQueryFunctions Functions, InMemoryOrderStatusStore Store, Guid[] Ids)> CreateAsync(int count = 3)
    {
        var store = new InMemoryOrderStatusStore();
        var ids = new Guid[count];
        for (var i = 0; i < count; i++)
        {
            ids[i] = Guid.NewGuid();
            await store.SetAsync(
                new OrderStatusRecord(ids[i], OrderStatus.Accepted, $"c-{i}", 1, Start.AddMinutes(i), Start.AddMinutes(i)),
                CancellationToken.None);
        }

        return (new OrderQueryFunctions(store), store, ids);
    }

    private static HttpRequest Request(string query = "", string? body = null, params (string Name, string Value)[] headers)
    {
        var context = new DefaultHttpContext();
        context.Request.QueryString = new QueryString(query);
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body ?? string.Empty));
        foreach (var (name, value) in headers)
        {
            context.Request.Headers[name] = value;
        }

        return context.Request;
    }

    [Fact]
    public async Task List_PagesWithLinkHeaderAndCursor()
    {
        var (functions, _, ids) = await CreateAsync();

        var firstRequest = Request("?limit=2&sort=createdAt");
        Assert.IsType<OkObjectResult>(await functions.List(firstRequest, CancellationToken.None));
        var link = firstRequest.HttpContext.Response.Headers["Link"].ToString();
        Assert.Contains("rel=\"next\"", link);
        Assert.Contains($"cursor={ids[1]}", link);

        var secondRequest = Request($"?limit=2&sort=createdAt&cursor={ids[1]}");
        Assert.IsType<OkObjectResult>(await functions.List(secondRequest, CancellationToken.None));
        Assert.False(secondRequest.HttpContext.Response.Headers.ContainsKey("Link"));
    }

    [Fact]
    public async Task List_UnknownCursor_Returns400()
    {
        var (functions, _, _) = await CreateAsync();

        var result = await functions.List(Request($"?cursor={Guid.NewGuid()}"), CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task Get_ReturnsEtag_AndNotModifiedWhenMatching()
    {
        var (functions, store, ids) = await CreateAsync(1);

        var first = Request();
        Assert.IsType<OkObjectResult>(await functions.Get(first, ids[0], CancellationToken.None));
        var etag = first.HttpContext.Response.Headers.ETag.ToString();
        Assert.False(string.IsNullOrEmpty(etag));

        var second = Request(headers: ("If-None-Match", etag));
        var result = await functions.Get(second, ids[0], CancellationToken.None);

        Assert.Equal(StatusCodes.Status304NotModified, Assert.IsType<StatusCodeResult>(result).StatusCode);
        Assert.NotNull(await store.GetAsync(ids[0], CancellationToken.None));
    }

    [Fact]
    public async Task Get_UnknownOrder_Returns404()
    {
        var (functions, _, _) = await CreateAsync(0);

        Assert.IsType<NotFoundObjectResult>(await functions.Get(Request(), Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task Patch_WithoutIfMatch_Returns428()
    {
        var (functions, _, ids) = await CreateAsync(1);

        var result = await functions.Patch(Request(body: "{\"customerId\":\"new\"}"), ids[0], CancellationToken.None);

        Assert.Equal(428, Assert.IsType<ObjectResult>(result).StatusCode);
    }

    [Fact]
    public async Task Patch_WithStaleIfMatch_Returns412()
    {
        var (functions, _, ids) = await CreateAsync(1);

        var result = await functions.Patch(
            Request(body: "{\"customerId\":\"new\"}", headers: ("If-Match", "\"stale\"")),
            ids[0],
            CancellationToken.None);

        Assert.Equal(412, Assert.IsType<ObjectResult>(result).StatusCode);
    }

    [Fact]
    public async Task Patch_WithCurrentEtag_UpdatesCustomerAndChangesEtag()
    {
        var (functions, store, ids) = await CreateAsync(1);
        var current = OrderQueryFunctions.ETagOf((await store.GetAsync(ids[0], CancellationToken.None))!);

        var request = Request(body: "{\"customerId\":\"new-customer\"}", headers: ("If-Match", current));
        var result = await functions.Patch(request, ids[0], CancellationToken.None);

        Assert.IsType<OkObjectResult>(result);
        var updated = (await store.GetAsync(ids[0], CancellationToken.None))!;
        Assert.Equal("new-customer", updated.CustomerId);
        Assert.NotEqual(current, request.HttpContext.Response.Headers.ETag.ToString());
    }

    [Fact]
    public async Task Patch_OnCompletedOrder_Returns409()
    {
        var (functions, store, ids) = await CreateAsync(1);
        var record = (await store.GetAsync(ids[0], CancellationToken.None))! with { Status = OrderStatus.Completed };
        await store.SetAsync(record, CancellationToken.None);

        var result = await functions.Patch(
            Request(body: "{\"customerId\":\"new\"}", headers: ("If-Match", OrderQueryFunctions.ETagOf(record))),
            ids[0],
            CancellationToken.None);

        Assert.IsType<ConflictObjectResult>(result);
    }

    [Fact]
    public async Task Cancel_PendingOrder_MarksFailedAndReturns204()
    {
        var (functions, store, ids) = await CreateAsync(1);

        var result = await functions.Cancel(Request(), ids[0], CancellationToken.None);

        Assert.IsType<NoContentResult>(result);
        Assert.Equal(OrderStatus.Failed, (await store.GetAsync(ids[0], CancellationToken.None))!.Status);
    }

    [Fact]
    public async Task Cancel_CompletedOrder_Returns409()
    {
        var (functions, store, ids) = await CreateAsync(1);
        await store.SetAsync((await store.GetAsync(ids[0], CancellationToken.None))! with { Status = OrderStatus.Completed }, CancellationToken.None);

        Assert.IsType<ConflictObjectResult>(await functions.Cancel(Request(), ids[0], CancellationToken.None));
    }

    [Fact]
    public async Task DeleteOlderThan_RemovesOnlyStaleRecords()
    {
        var (_, store, ids) = await CreateAsync(3);

        var removed = await store.DeleteOlderThanAsync(Start.AddMinutes(1), CancellationToken.None);

        Assert.Equal(1, removed);
        Assert.Null(await store.GetAsync(ids[0], CancellationToken.None));
        Assert.NotNull(await store.GetAsync(ids[1], CancellationToken.None));
    }

    [Fact]
    public async Task DeadLetter_MarksOrderFailed()
    {
        var (_, store, ids) = await CreateAsync(1);
        var handler = new OrderDeadLetterFunction(store, NullLogger<OrderDeadLetterFunction>.Instance);

        await handler.Run(new OrderQueueMessage(ids[0], "c-0", [new OrderLine { Sku = "A", Quantity = 1 }], Start), CancellationToken.None);

        Assert.Equal(OrderStatus.Failed, (await store.GetAsync(ids[0], CancellationToken.None))!.Status);
    }
}

public class WebhookReplayProtectionTests
{
    private const string Secret = "unit-test-secret-1234567890";
    private const string Payload = """{"id":"evt-1","type":"order.created"}""";

    private static WebhookFunctions Create(IWebhookReplayGuard? guard = null) => new(
        Microsoft.Extensions.Options.Options.Create(new WebhookOptions
        {
            Secret = Secret,
            SignatureHeader = "X-Webhook-Signature",
            RequireTimestamp = true,
            ToleranceSeconds = 300,
        }),
        NullLogger<WebhookFunctions>.Instance,
        guard ?? new InMemoryWebhookReplayGuard());

    private static HttpRequest Request(string timestamp, string signature)
    {
        var context = new DefaultHttpContext();
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(Payload));
        context.Request.Headers["X-Webhook-Signature"] = signature;
        if (timestamp.Length > 0)
        {
            context.Request.Headers["X-Webhook-Timestamp"] = timestamp;
        }

        return context.Request;
    }

    private static string SignWith(string timestamp) =>
        WebhookSignature.Compute(Secret, Encoding.UTF8.GetBytes(timestamp + "." + Payload));

    private static string Now(int offsetSeconds = 0) =>
        DateTimeOffset.UtcNow.AddSeconds(offsetSeconds).ToUnixTimeSeconds().ToString();

    [Fact]
    public async Task FreshSignedTimestamp_Returns200()
    {
        var ts = Now();

        var result = await Create().Receive(Request(ts, SignWith(ts)), CancellationToken.None);

        Assert.IsType<OkObjectResult>(result);
    }

    [Fact]
    public async Task SameEventTwice_SecondReturns409()
    {
        var functions = Create();
        var ts = Now();

        Assert.IsType<OkObjectResult>(await functions.Receive(Request(ts, SignWith(ts)), CancellationToken.None));
        var second = await functions.Receive(Request(ts, SignWith(ts)), CancellationToken.None);

        Assert.IsType<ConflictObjectResult>(second);
    }

    [Fact]
    public async Task StaleTimestamp_Returns401()
    {
        var ts = Now(-3600);

        var result = await Create().Receive(Request(ts, SignWith(ts)), CancellationToken.None);

        Assert.IsType<UnauthorizedResult>(result);
    }

    [Fact]
    public async Task MissingTimestamp_Returns401()
    {
        var result = await Create().Receive(Request(string.Empty, SignWith(Now())), CancellationToken.None);

        Assert.IsType<UnauthorizedResult>(result);
    }

    [Fact]
    public async Task BodyOnlySignature_IsRejectedWhenTimestampRequired()
    {
        var bodyOnly = WebhookSignature.Compute(Secret, Encoding.UTF8.GetBytes(Payload));

        var result = await Create().Receive(Request(Now(), bodyOnly), CancellationToken.None);

        Assert.IsType<UnauthorizedResult>(result);
    }
}
