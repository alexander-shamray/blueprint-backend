using Common.Application;
using Payments.Domain.Intents;

namespace Payments.Application.Intents.StartPayment;

/// <summary>The work of an authorisation, answering one of <see cref="StartOutcomes"/> (ADR-253).</summary>
/// <remarks>
/// Apart from <c>AuthorisePaymentCommand</c> because the bus consumer takes a command that answers a bare result,
/// and the reconciliation loop paces by what the work came to. Two units of work, so it opens none (ADR-235).
/// </remarks>
public sealed record StartPaymentCommand(PaymentIntentId Payment, decimal Amount, string Currency)
    : ICommand<Result<string>>, ISpansUnitsOfWork;

/// <summary>What <see cref="StartPaymentCommand"/> came to.</summary>
public static class StartOutcomes
{
    /// <summary>The provider was asked to start the payment, and its answer applied.</summary>
    public const string Started = "started";

    /// <summary>The intent had its answer already, or its order was never to be charged.</summary>
    public const string Acknowledged = "acknowledged";

    /// <summary>The intent is cancelled and its channel holds nothing under its start key: none was opened.</summary>
    public const string NothingHeld = "nothing_held";
}
