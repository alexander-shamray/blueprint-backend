using Common.Application;

namespace Payments.Application.Reconciliation.ReconcilePayment;

/// <summary>Asks the provider about one payment a check is owed for, as the loop's claim read it (ADR-251).</summary>
/// <remarks>
/// The provider is asked with no unit of work open, so the command opens none (ADR-235). Not keyed: every move it
/// leads to is guarded by the intent's status under the order's lock.
/// </remarks>
/// <param name="Reference">Null for an intent Start never answered, which has Start issued again.</param>
/// <param name="Closing">The last check of a cancelled payment: nothing found ends its checks.</param>
public sealed record ReconcilePaymentCommand(
    Guid OrderId,
    string Channel,
    string? Reference,
    decimal Amount,
    string Currency,
    bool Closing)
    : ICommand<Result<string>>, ISpansUnitsOfWork;
