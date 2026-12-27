using Common.Application;

namespace Payments.Application.Refunds.AskSavedRefund;

/// <summary>Asks the provider for one of the order's refunds that a unit before it saved (ADR-406).</summary>
/// <param name="Refused">The refunds this delivery's provider refused as other requests, which wait for a person.
/// </param>
public sealed record AskSavedRefundCommand(Guid OrderId, IReadOnlyList<Guid> Refused)
    : ICommand<Result<AskedRefund?>>;

/// <summary>The refund asked for; null where the order has none left to ask for.</summary>
/// <param name="Fault">Why its provider refused the id as another request's, which leaves it to be asked for.</param>
public sealed record AskedRefund(Guid RefundId, string? Fault);
