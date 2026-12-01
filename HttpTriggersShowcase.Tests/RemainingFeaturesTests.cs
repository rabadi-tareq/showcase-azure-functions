using HttpTriggersShowcase.Functions;
using HttpTriggersShowcase.Models;
using HttpTriggersShowcase.Options;
using HttpTriggersShowcase.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

namespace HttpTriggersShowcase.Tests;

public class RemainingFeaturesTests
{
    private static readonly DateTimeOffset Now = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task InMemoryReplayGuard_AcceptsOnceThenRejects_AndForgetsAfterWindow()
    {
        var guard = new InMemoryWebhookReplayGuard();
        var window = TimeSpan.FromMinutes(5);

        Assert.True(await guard.TryRegisterAsync("e1", Now, window, CancellationToken.None));
        Assert.False(await guard.TryRegisterAsync("e1", Now.AddSeconds(10), window, CancellationToken.None));
        Assert.True(await guard.TryRegisterAsync("e1", Now.AddMinutes(10), window, CancellationToken.None));
    }

    [Fact]
    public async Task Processor_SkipsCancelledOrder_AndEmitsNoEvent()
    {
        var store = new InMemoryOrderStatusStore();
        var id = Guid.NewGuid();
        await store.SetAsync(new OrderStatusRecord(id, OrderStatus.Failed, "c", 1, Now, Now), CancellationToken.None);
        var processor = new OrderProcessorFunction(store, NullLogger<OrderProcessorFunction>.Instance);

        var result = await processor.Run(new OrderQueueMessage(id, "c", [new OrderLine { Sku = "A", Quantity = 1 }], Now), CancellationToken.None);

        Assert.Null(result);
        Assert.Equal(OrderStatus.Failed, (await store.GetAsync(id, CancellationToken.None))!.Status);
    }

    [Fact]
    public async Task Processor_CompletesOrder_AndEmitsEvent()
    {
        var store = new InMemoryOrderStatusStore();
        var id = Guid.NewGuid();
        var processor = new OrderProcessorFunction(store, NullLogger<OrderProcessorFunction>.Instance);

        var result = await processor.Run(new OrderQueueMessage(id, "c", [new OrderLine { Sku = "A", Quantity = 1 }], Now), CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(id, result!.OrderId);
        Assert.Equal(OrderStatus.Completed, (await store.GetAsync(id, CancellationToken.None))!.Status);
    }

    [Fact]
    public async Task Stream_UnknownOrder_Returns404()
    {
        var functions = new OrderStreamFunctions(new InMemoryOrderStatusStore());
        var context = new DefaultHttpContext();

        await functions.Stream(context.Request, Guid.NewGuid(), CancellationToken.None);

        Assert.Equal(StatusCodes.Status404NotFound, context.Response.StatusCode);
    }

    [Fact]
    public async Task Stream_CompletedOrder_WritesOneEventAndCloses()
    {
        var store = new InMemoryOrderStatusStore();
        var id = Guid.NewGuid();
        await store.SetAsync(new OrderStatusRecord(id, OrderStatus.Completed, "c", 1, Now, Now), CancellationToken.None);
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        await new OrderStreamFunctions(store).Stream(context.Request, id, CancellationToken.None);

        context.Response.Body.Position = 0;
        var text = new StreamReader(context.Response.Body).ReadToEnd();
        Assert.Equal("text/event-stream", context.Response.ContentType);
        Assert.Contains("event: status", text);
        Assert.Contains("\"status\":\"completed\"", text);
    }

    [Fact]
    public async Task OutboundWebhook_WithoutTarget_DoesNothing()
    {
        var client = new OutboundWebhookClient(
            new HttpClient(),
            Microsoft.Extensions.Options.Options.Create(new OutboundWebhookOptions()),
            NullLogger<OutboundWebhookClient>.Instance);

        await client.SendAsync("e", "t", new { }, CancellationToken.None);
    }
}
