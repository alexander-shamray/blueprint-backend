using Common.Application;

namespace Payments.Application.Reconciliation.ReconcilePayment;

/// <summary>Asks the provider about one payment a check is owed for, as the loop's claim read it (ADR-252).</summary>
/// <remarks>Opens no unit, as the provider is asked with none open (ADR-235); not keyed, the lock guards it.</remarks>
/// <param name="Reference">Null for an intent with no answer to Start, which is started again or asked about.</param>
/// <param name="Closing">The last check of a cancelled payment: nothing found ends its checks.</param>
public sealed record ReconcilePaymentCommand(
    Guid OrderId,
    string Channel,
    string? Reference,
    decimal Amount,
    string Currency,
    bool Closing)
    : ICommand<Result<string>>, ISpansUnitsOfWork;
