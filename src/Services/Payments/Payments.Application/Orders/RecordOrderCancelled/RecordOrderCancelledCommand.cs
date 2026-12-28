using Common.Application;

namespace Payments.Application.Orders.RecordOrderCancelled;

/// <summary>Records the cancellation and ends one of the order's payments, one aggregate to a unit (§2.3).</summary>
/// <param name="Sequence">The payment to end, zero for the live attempt at the first; the stamp is the first
/// cancellation's however often it is sent.</param>
/// <returns>The sequences of the order's supplements, each to be ended the same way (ADR-372).</returns>
public sealed record RecordOrderCancelledCommand(Guid OrderId, DateTimeOffset CancelledAt, int Sequence = 0)
    : ICommand<Result<IReadOnlyList<int>>>;
