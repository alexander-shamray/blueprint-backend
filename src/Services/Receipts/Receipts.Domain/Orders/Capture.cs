namespace Receipts.Domain.Orders;

/// <summary>Money taken for the order, one per payment, named by the provider's reference for it.</summary>
/// <param name="Channel">The payment channel's name; null from a publisher that stated none (ADR-361).</param>
public sealed record Capture(
    string Reference,
    decimal Amount,
    string Currency,
    DateTimeOffset CapturedAt,
    string? Channel = null);
