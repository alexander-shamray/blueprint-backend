using Common.Application;
using Payments.Domain.Refunds;

namespace Payments.Application.Refunds.RefundPayment;

/// <summary>Returns money a captured payment took, in whole or in part, to the bus or an operator (ADR-258).</summary>
/// <remarks>No <c>IIdempotentCommand</c>: <see cref="RefundId"/> is the key, found under the order's lock.</remarks>
/// <param name="Lines">The order's lines it is for, kept and published and held to no order (ADR-361).</param>
/// <param name="Sequence">Which of the order's payments returns it, the first where none is named (ADR-372).</param>
/// <param name="RequestedBy">The operator who asked over HTTP; the bus names nobody.</param>
public sealed record RefundPaymentCommand(
    Guid OrderId,
    Guid RefundId,
    decimal Amount,
    string Currency,
    string Reason,
    IReadOnlyList<RefundLine>? Lines = null,
    int Sequence = 0,
    Guid? RequestedBy = null) : ICommand<Result>;
