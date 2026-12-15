namespace Receipts.Domain.Orders;

/// <summary>Money taken for the order, one per payment, named by the provider's reference for it.</summary>
public sealed record Capture(string Reference, decimal Amount, string Currency, DateTimeOffset CapturedAt);
