namespace DurableShowcase.Models;

public sealed record OrderLine(string Sku, int Quantity, decimal UnitPrice);

/// <summary>HTTP request body for starting a saga.</summary>
public sealed record OrderRequest(string CustomerId, IReadOnlyList<OrderLine> Lines);

/// <summary>Orchestration input. Must be serializable and must not change shape while instances are in flight.</summary>
public sealed record OrderInput(string OrderId, string CustomerId, IReadOnlyList<OrderLine> Lines)
{
    public static decimal TotalOf(OrderInput input) => input.Lines.Sum(l => l.Quantity * l.UnitPrice);
}

public sealed record ValidationResult(bool IsValid, string? Reason);

public sealed record PaymentRequest(string OrderId, string CustomerId, decimal Amount);

public sealed record ShipmentRequest(string OrderId, OrderLine Line);

public sealed record CompensationRequest(string OrderId, string Reference);

public sealed record ApprovalDecision(bool Approved, string Approver, string? Comment);

/// <summary>Published through SetCustomStatus so callers can see progress while the saga runs.</summary>
public sealed record SagaProgress(string Step, string? Detail = null);

public static class OrderOutcome
{
    public const string Completed = "Completed";
    public const string Rejected = "Rejected";
    public const string Compensated = "Compensated";
}

public sealed record OrderResult(
    string OrderId,
    string Outcome,
    string? Reason,
    string? ReservationId,
    string? PaymentId,
    IReadOnlyList<string> Shipments);
