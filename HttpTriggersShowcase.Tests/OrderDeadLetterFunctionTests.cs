using HttpTriggersShowcase.Functions;
using HttpTriggersShowcase.Models;
using HttpTriggersShowcase.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace HttpTriggersShowcase.Tests;

public class OrderDeadLetterFunctionTests
{
    private static readonly DateTimeOffset Created = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static OrderQueueMessage Message(Guid id) =>
        new(id, "cust-1", [new OrderLine { Sku = "A", Quantity = 1 }, new OrderLine { Sku = "B", Quantity = 2 }], Created);

    private static OrderDeadLetterFunction Create(IOrderStatusStore store) =>
        new(store, NullLogger<OrderDeadLetterFunction>.Instance);

    [Theory]
    [InlineData(OrderStatus.Accepted)]
    [InlineData(OrderStatus.Processing)]
    [InlineData(OrderStatus.Completed)]
    public async Task PoisonMessage_MarksExistingOrderFailed_KeepingOtherFields(OrderStatus before)
    {
        var store = new InMemoryOrderStatusStore();
        var id = Guid.NewGuid();
        await store.SetAsync(new OrderStatusRecord(id, before, "cust-1", 2, Created, Created), CancellationToken.None);

        await Create(store).Run(Message(id), CancellationToken.None);

        var record = await store.GetAsync(id, CancellationToken.None);
        Assert.NotNull(record);
        Assert.Equal(OrderStatus.Failed, record!.Status);
        Assert.Equal("cust-1", record.CustomerId);
        Assert.Equal(2, record.LineCount);
        Assert.Equal(Created, record.CreatedAt);
        Assert.True(record.UpdatedAt > Created);
    }

    [Fact]
    public async Task PoisonMessage_WithoutStatusRecord_CreatesFailedRecordFromMessage()
    {
        var store = new InMemoryOrderStatusStore();
        var id = Guid.NewGuid();

        await Create(store).Run(Message(id), CancellationToken.None);

        var record = await store.GetAsync(id, CancellationToken.None);
        Assert.NotNull(record);
        Assert.Equal(OrderStatus.Failed, record!.Status);
        Assert.Equal("cust-1", record.CustomerId);
        Assert.Equal(2, record.LineCount);
        Assert.Equal(Created, record.CreatedAt);
    }

    [Fact]
    public async Task PoisonMessage_AlreadyFailed_StaysFailed()
    {
        var store = new InMemoryOrderStatusStore();
        var id = Guid.NewGuid();
        await store.SetAsync(new OrderStatusRecord(id, OrderStatus.Failed, "cust-1", 2, Created, Created), CancellationToken.None);

        await Create(store).Run(Message(id), CancellationToken.None);

        Assert.Equal(OrderStatus.Failed, (await store.GetAsync(id, CancellationToken.None))!.Status);
    }
}
