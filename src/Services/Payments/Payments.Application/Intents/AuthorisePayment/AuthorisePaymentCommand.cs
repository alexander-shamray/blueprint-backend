using Common.Application;

namespace Payments.Application.Intents.AuthorisePayment;

/// <summary>§3.2's Accepts column, with no payer, which the record supplies (ADR-028).</summary>
/// <remarks>Two units of work with the provider asked between them, so it opens none of its own (ADR-235).</remarks>
public sealed record AuthorisePaymentCommand(Guid OrderId, decimal Amount, string Currency)
    : ICommand<Result>, ISpansUnitsOfWork;
