using DurableShowcase.Models;
using Microsoft.Azure.Functions.Worker;
using Microsoft.DurableTask;
using Microsoft.Extensions.Logging;

namespace DurableShowcase.Orchestrations;

/// <summary>
/// Order saga: validate, reserve, (approve if large), charge, ship in parallel; compensate in reverse on failure.
/// Orchestrator code must be deterministic: no DateTime.UtcNow, Guid.NewGuid, I/O, or non-durable awaits.
/// </summary>
public static class OrderSagaOrchestrator
{
    public const string Name = nameof(OrderSagaOrchestrator);
    public const string ApprovalEvent = "ApprovalDecision";
    public const decimal ApprovalThreshold = 1000m;
    public static readonly TimeSpan ApprovalTimeout = TimeSpan.FromHours(24);

    /// <summary>Transient failures: 3 attempts, 5s then 10s, capped at 1 minute.</summary>
    public static readonly TaskOptions RetryOptions = TaskOptions.FromRetryPolicy(
        new RetryPolicy(maxNumberOfAttempts: 3, firstRetryInterval: TimeSpan.FromSeconds(5), backoffCoefficient: 2.0, maxRetryInterval: TimeSpan.FromMinutes(1)));

    [Function(Name)]
    public static Task<OrderResult> Run([OrchestrationTrigger] TaskOrchestrationContext context)
    {
        var input = context.GetInput<OrderInput>() ?? throw new InvalidOperationException("Orchestration input is required.");
        return RunAsync(context, input, context.CreateReplaySafeLogger(Name));
    }

    public static async Task<OrderResult> RunAsync(TaskOrchestrationContext context, OrderInput input, ILogger logger)
    {
        context.SetCustomStatus(new SagaProgress("Validating"));
        var validation = await context.CallActivityAsync<ValidationResult>(nameof(OrderActivities.ValidateOrder), input);
        if (!validation.IsValid)
        {
            context.SetCustomStatus(new SagaProgress(OrderOutcome.Rejected, validation.Reason));
            return new OrderResult(input.OrderId, OrderOutcome.Rejected, validation.Reason, null, null, []);
        }

        var compensations = new Stack<(string Activity, CompensationRequest Request)>();
        string? reservationId = null;
        string? paymentId = null;
        try
        {
            context.SetCustomStatus(new SagaProgress("ReservingInventory"));
            reservationId = await context.CallActivityAsync<string>(nameof(OrderActivities.ReserveInventory), input, RetryOptions);
            compensations.Push((nameof(OrderActivities.ReleaseInventory), new CompensationRequest(input.OrderId, reservationId)));

            var total = OrderInput.TotalOf(input);
            if (total >= ApprovalThreshold)
            {
                context.SetCustomStatus(new SagaProgress("AwaitingApproval", $"Total {total} requires approval."));
                var decision = await WaitForApprovalAsync(context);
                if (decision is null || !decision.Approved)
                {
                    var reason = decision is null
                        ? "Approval timed out."
                        : $"Rejected by {decision.Approver}: {decision.Comment}";
                    await CompensateAsync(context, compensations, logger);
                    context.SetCustomStatus(new SagaProgress(OrderOutcome.Rejected, reason));
                    return new OrderResult(input.OrderId, OrderOutcome.Rejected, reason, reservationId, null, []);
                }
            }

            context.SetCustomStatus(new SagaProgress("ChargingPayment"));
            paymentId = await context.CallActivityAsync<string>(
                nameof(OrderActivities.ChargePayment),
                new PaymentRequest(input.OrderId, input.CustomerId, total),
                RetryOptions);
            compensations.Push((nameof(OrderActivities.RefundPayment), new CompensationRequest(input.OrderId, paymentId)));

            context.SetCustomStatus(new SagaProgress("Shipping", $"{input.Lines.Count} shipment(s)"));
            var shipments = await Task.WhenAll(input.Lines.Select(line =>
                context.CallActivityAsync<string>(nameof(OrderActivities.ShipLine), new ShipmentRequest(input.OrderId, line), RetryOptions)));

            context.SetCustomStatus(new SagaProgress(OrderOutcome.Completed));
            return new OrderResult(input.OrderId, OrderOutcome.Completed, null, reservationId, paymentId, shipments);
        }
        catch (TaskFailedException ex)
        {
            logger.LogWarning("Order {OrderId} failed at {Activity}; compensating.", input.OrderId, ex.TaskName);
            await CompensateAsync(context, compensations, logger);
            var reason = $"{ex.TaskName} failed: {ex.FailureDetails?.ErrorMessage ?? ex.Message}";
            context.SetCustomStatus(new SagaProgress(OrderOutcome.Compensated, reason));
            return new OrderResult(input.OrderId, OrderOutcome.Compensated, reason, reservationId, paymentId, []);
        }
    }

    /// <summary>Human interaction: the first of the approval event or the durable timer wins. Returns null on timeout.</summary>
    private static async Task<ApprovalDecision?> WaitForApprovalAsync(TaskOrchestrationContext context)
    {
        using var timerCancellation = new CancellationTokenSource();
        var deadline = context.CurrentUtcDateTime.Add(ApprovalTimeout);
        var timer = context.CreateTimer(deadline, timerCancellation.Token);
        var approval = context.WaitForExternalEvent<ApprovalDecision>(ApprovalEvent, CancellationToken.None);

        var winner = await Task.WhenAny(approval, timer);
        if (winner == approval)
        {
            timerCancellation.Cancel();
            return approval.Result;
        }

        return null;
    }

    /// <summary>Undo completed steps in reverse order. A failed compensation is logged and the rest still run.</summary>
    private static async Task CompensateAsync(
        TaskOrchestrationContext context,
        Stack<(string Activity, CompensationRequest Request)> compensations,
        ILogger logger)
    {
        while (compensations.Count > 0)
        {
            var (activity, request) = compensations.Pop();
            try
            {
                await context.CallActivityAsync(activity, request, RetryOptions);
            }
            catch (TaskFailedException ex)
            {
                logger.LogError("Compensation {Activity} for order {OrderId} failed: {Error}. Manual follow-up required.",
                    activity, request.OrderId, ex.FailureDetails?.ErrorMessage ?? ex.Message);
            }
        }
    }
}
