namespace Receipts.Domain.Orders;

/// <summary>Money taken for the order, one per payment, named by the provider's reference for it.</summary>
/// <param name="Channel">The payment channel's name; null from a publisher that stated none (ADR-361).</param>
/// <param name="Returning">How much of it goes back at once, by a refund the sale waits for (ADR-399).</param>
public sealed record Capture(
    string Reference,
    decimal Amount,
    string Currency,
    DateTimeOffset CapturedAt,
    string? Channel = null,
    decimal Returning = 0m);
