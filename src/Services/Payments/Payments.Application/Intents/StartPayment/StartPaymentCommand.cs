using Common.Application;
using Payments.Application.Provider;
using Payments.Domain.Intents;

namespace Payments.Application.Intents.StartPayment;

/// <summary>The work of an authorisation, answering what it came to (ADR-253).</summary>
/// <remarks>
/// Apart from <c>AuthorisePaymentCommand</c> because the bus consumer takes a command that answers a bare result,
/// and the reconciliation loop paces by what the work came to. Two units of work, so it opens none (ADR-235).
/// </remarks>
public sealed record StartPaymentCommand(PaymentIntentId Payment, decimal Amount, string Currency)
    : ICommand<Result<StartedPayment>>, ISpansUnitsOfWork;

/// <summary>What the command came to, and the payment it leaves to be returned.</summary>
/// <param name="Outcome">One of <see cref="StartOutcomes"/>.</param>
/// <param name="Taken">The provider's read of it, set for <see cref="StartOutcomes.TakenAfterEnd"/> alone.</param>
public sealed record StartedPayment(string Outcome, ProviderPayment? Taken = null);

/// <summary>What <see cref="StartPaymentCommand"/> came to.</summary>
public static class StartOutcomes
{
    /// <summary>The provider was asked to start the payment, and its answer applied.</summary>
    public const string Started = "started";

    /// <summary>The intent had its answer already, or its order was never to be charged.</summary>
    public const string Acknowledged = "acknowledged";

    /// <summary>The intent is cancelled and its channel holds nothing under its start key: none was opened.</summary>
    public const string NothingHeld = "nothing_held";

    /// <summary>The intent is cancelled and its channel took the money: recorded, and owed back (ADR-417).</summary>
    public const string TakenAfterEnd = "taken_after_end";
}
