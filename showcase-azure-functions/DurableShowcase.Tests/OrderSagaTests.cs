using DurableShowcase.Models;
using DurableShowcase.Orchestrations;
using Microsoft.Extensions.Logging.Abstractions;

namespace DurableShowcase.Tests;

public class OrderSagaTests
{
    private static readonly OrderActivities Activities = new(NullLogger<OrderActivities>.Instance);

    private static object? RealActivities(string name, object? input) => name switch
    {
        nameof(OrderActivities.ValidateOrder) => Activities.ValidateOrder((OrderInput)input!),
        nameof(OrderActivities.ReserveInventory) => Activities.ReserveInventory((OrderInput)input!),
        nameof(OrderActivities.ChargePayment) => Activities.ChargePayment((PaymentRequest)input!),
        nameof(OrderActivities.ShipLine) => Activities.ShipLine((ShipmentRequest)input!),
        _ => null,
    };

    private static OrderInput Order(string customer = "c1", params OrderLine[] lines) =>
        new("o1", customer, lines.Length == 0 ? [new OrderLine("SKU-1", 2, 10m)] : lines);

    private static Task<OrderResult> Run(FakeOrchestrationContext ctx, OrderInput input) =>
        OrderSagaOrchestrator.RunAsync(ctx, input, NullLogger.Instance);

    [Fact]
    public void Validate_rejects_missing_customer_and_bad_lines()
    {
        Assert.False(Activities.ValidateOrder(Order(customer: "")).IsValid);
        Assert.False(Activities.ValidateOrder(new OrderInput("o1", "c1", [])).IsValid);
        Assert.False(Activities.ValidateOrder(Order("c1", new OrderLine("SKU", 0, 1m))).IsValid);
        Assert.True(Activities.ValidateOrder(Order()).IsValid);
    }

    [Fact]
    public void TotalOf_sums_lines()
    {
        Assert.Equal(35m, OrderInput.TotalOf(Order("c1", new OrderLine("A", 2, 10m), new OrderLine("B", 3, 5m))));
    }

    [Fact]
    public async Task Happy_path_completes_and_ships_every_line()
    {
        var ctx = new FakeOrchestrationContext(RealActivities);
        var result = await Run(ctx, Order("c1", new OrderLine("A", 1, 10m), new OrderLine("B", 1, 10m)));

        Assert.Equal(OrderOutcome.Completed, result.Outcome);
        Assert.Equal("res-o1", result.ReservationId);
        Assert.Equal("pay-o1", result.PaymentId);
        Assert.Equal(2, result.Shipments.Count);
        Assert.DoesNotContain(nameof(OrderActivities.ReleaseInventory), ctx.CalledActivities);
    }

    [Fact]
    public async Task Invalid_order_is_rejected_without_side_effects()
    {
        var ctx = new FakeOrchestrationContext(RealActivities);
        var result = await Run(ctx, Order(customer: ""));

        Assert.Equal(OrderOutcome.Rejected, result.Outcome);
        Assert.Equal([nameof(OrderActivities.ValidateOrder)], ctx.CalledActivities);
    }

    [Fact]
    public async Task Out_of_stock_fails_before_anything_to_compensate()
    {
        var ctx = new FakeOrchestrationContext(RealActivities);
        var result = await Run(ctx, Order("c1", new OrderLine("OUT-1", 1, 10m)));

        Assert.Equal(OrderOutcome.Compensated, result.Outcome);
        Assert.DoesNotContain(nameof(OrderActivities.ReleaseInventory), ctx.CalledActivities);
    }

    [Fact]
    public async Task Payment_failure_releases_inventory()
    {
        var ctx = new FakeOrchestrationContext(RealActivities);
        var result = await Run(ctx, Order(customer: "declined"));

        Assert.Equal(OrderOutcome.Compensated, result.Outcome);
        Assert.Contains(nameof(OrderActivities.ReleaseInventory), ctx.CalledActivities);
        Assert.DoesNotContain(nameof(OrderActivities.RefundPayment), ctx.CalledActivities);
    }

    [Fact]
    public async Task Shipping_failure_refunds_then_releases_in_reverse_order()
    {
        var ctx = new FakeOrchestrationContext(RealActivities);
        var result = await Run(ctx, Order("c1", new OrderLine("NOSHIP-1", 1, 10m)));

        Assert.Equal(OrderOutcome.Compensated, result.Outcome);
        var refund = ctx.CalledActivities.IndexOf(nameof(OrderActivities.RefundPayment));
        var release = ctx.CalledActivities.IndexOf(nameof(OrderActivities.ReleaseInventory));
        Assert.True(refund >= 0 && release > refund);
    }

    [Fact]
    public async Task Large_order_waits_for_approval_then_completes()
    {
        var ctx = new FakeOrchestrationContext(RealActivities);
        var run = Run(ctx, Order("c1", new OrderLine("BIG", 1, 5000m)));

        Assert.False(run.IsCompleted);
        Assert.Contains(ctx.CustomStatuses, s => s is SagaProgress { Step: "AwaitingApproval" });

        ctx.ExternalEvent.SetResult(new ApprovalDecision(true, "manager", null));
        var result = await run;

        Assert.Equal(OrderOutcome.Completed, result.Outcome);
    }

    [Fact]
    public async Task Large_order_rejected_releases_inventory()
    {
        var ctx = new FakeOrchestrationContext(RealActivities);
        var run = Run(ctx, Order("c1", new OrderLine("BIG", 1, 5000m)));

        ctx.ExternalEvent.SetResult(new ApprovalDecision(false, "manager", "too risky"));
        var result = await run;

        Assert.Equal(OrderOutcome.Rejected, result.Outcome);
        Assert.Contains("too risky", result.Reason);
        Assert.Contains(nameof(OrderActivities.ReleaseInventory), ctx.CalledActivities);
        Assert.DoesNotContain(nameof(OrderActivities.ChargePayment), ctx.CalledActivities);
    }

    [Fact]
    public async Task Approval_timeout_rejects_and_releases_inventory()
    {
        var ctx = new FakeOrchestrationContext(RealActivities);
        var run = Run(ctx, Order("c1", new OrderLine("BIG", 1, 5000m)));

        ctx.Timer.SetResult(ctx.CurrentUtcDateTime);
        var result = await run;

        Assert.Equal(OrderOutcome.Rejected, result.Outcome);
        Assert.Equal("Approval timed out.", result.Reason);
        Assert.Contains(nameof(OrderActivities.ReleaseInventory), ctx.CalledActivities);
    }
}
