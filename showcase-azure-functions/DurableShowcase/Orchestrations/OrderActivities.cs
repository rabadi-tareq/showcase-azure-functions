using DurableShowcase.Models;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace DurableShowcase.Orchestrations;

/// <summary>
/// Activities do the real I/O. They may run more than once (retries, at-least-once delivery), so real
/// implementations must be idempotent, keyed on OrderId. These simulate external systems; magic values
/// trigger failures for demos: SKU "OUT-*" (no stock), customer "declined" (payment), SKU "NOSHIP-*" (shipping).
/// </summary>
public sealed class OrderActivities(ILogger<OrderActivities> logger)
{
    [Function(nameof(ValidateOrder))]
    public ValidationResult ValidateOrder([ActivityTrigger] OrderInput input)
    {
        if (string.IsNullOrWhiteSpace(input.CustomerId))
        {
            return new ValidationResult(false, "customerId is required.");
        }

        if (input.Lines is null || input.Lines.Count == 0)
        {
            return new ValidationResult(false, "At least one line is required.");
        }

        if (input.Lines.Any(l => string.IsNullOrWhiteSpace(l.Sku) || l.Quantity <= 0 || l.UnitPrice < 0))
        {
            return new ValidationResult(false, "Every line needs a sku, a positive quantity, and a non-negative unit price.");
        }

        return new ValidationResult(true, null);
    }

    [Function(nameof(ReserveInventory))]
    public string ReserveInventory([ActivityTrigger] OrderInput input)
    {
        var missing = input.Lines.FirstOrDefault(l => l.Sku.StartsWith("OUT-", StringComparison.OrdinalIgnoreCase));
        if (missing is not null)
        {
            throw new InvalidOperationException($"SKU {missing.Sku} is out of stock.");
        }

        logger.LogInformation("Reserved inventory for order {OrderId}.", input.OrderId);
        return $"res-{input.OrderId}";
    }

    [Function(nameof(ChargePayment))]
    public string ChargePayment([ActivityTrigger] PaymentRequest request)
    {
        if (string.Equals(request.CustomerId, "declined", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Payment declined.");
        }

        logger.LogInformation("Charged {Amount} for order {OrderId}.", request.Amount, request.OrderId);
        return $"pay-{request.OrderId}";
    }

    [Function(nameof(ShipLine))]
    public string ShipLine([ActivityTrigger] ShipmentRequest request)
    {
        if (request.Line.Sku.StartsWith("NOSHIP-", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"SKU {request.Line.Sku} cannot be shipped.");
        }

        logger.LogInformation("Shipped {Sku} x{Quantity} for order {OrderId}.", request.Line.Sku, request.Line.Quantity, request.OrderId);
        return $"ship-{request.OrderId}-{request.Line.Sku}";
    }

    [Function(nameof(ReleaseInventory))]
    public void ReleaseInventory([ActivityTrigger] CompensationRequest request) =>
        logger.LogInformation("Released reservation {Reference} for order {OrderId}.", request.Reference, request.OrderId);

    [Function(nameof(RefundPayment))]
    public void RefundPayment([ActivityTrigger] CompensationRequest request) =>
        logger.LogInformation("Refunded payment {Reference} for order {OrderId}.", request.Reference, request.OrderId);
}
