using Common.Application;

namespace Payments.Application.Intents.AuthorisePayment;

/// <summary>§3.2's Accepts column, with no payer, which the record supplies (ADR-028).</summary>
/// <remarks>It dispatches <c>StartPaymentCommand</c>, which spans units, so it opens none of its own (§6.3).</remarks>
/// <param name="Attempt">Which attempt at the order's first payment; one is the first.</param>
public sealed record AuthorisePaymentCommand(Guid OrderId, decimal Amount, string Currency, int Attempt = 1)
    : ICommand<Result>, ISpansUnitsOfWork;
