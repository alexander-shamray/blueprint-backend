using Common.Application;

namespace Payments.Application.Orders.RecordOrderPlaced;

public sealed record RecordOrderPlacedCommand(
    Guid OrderId,
    Guid CustomerId,
    decimal TotalAmount,
    decimal AuthorisationAmount,
    string Currency,
    DateTimeOffset PlacedAt,
    IReadOnlyList<Guid> ErasedUnder,
    string? Channel = null) : ICommand<Result>;
