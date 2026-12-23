using Common.Application;

namespace Payments.Application.Intents.AuthoriseSupplement;

/// <summary>Has an accepted proposal's supplement paid, beside the order's first payment (ADR-372).</summary>
/// <remarks>As <c>AuthorisePaymentCommand</c>: no payer (ADR-028), and no unit of work of its own (§6.3).</remarks>
/// <param name="Sequence">The number Ordering gave the supplement, one or more.</param>
public sealed record AuthoriseSupplementCommand(Guid OrderId, int Sequence, decimal Amount, string Currency)
    : ICommand<Result>, ISpansUnitsOfWork;
