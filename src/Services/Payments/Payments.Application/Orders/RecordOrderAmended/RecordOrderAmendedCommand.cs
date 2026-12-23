using Common.Application;

namespace Payments.Application.Orders.RecordOrderAmended;

/// <summary>Records an amendment's total, and refunds at most one payment's part of what is kept above it.</summary>
/// <param name="Supplement">The supplement the amendment was applied with, if any (ADR-372).</param>
/// <param name="Next">Where the unit before left off; null for the first.</param>
/// <returns>What the next unit is to go on with, or null once nothing more is owed (ADR-372).</returns>
public sealed record RecordOrderAmendedCommand(
    Guid OrderId,
    int Revision,
    decimal TotalAmount,
    string Currency,
    int? Supplement = null,
    AmendedReturn? Next = null)
    : ICommand<Result<AmendedReturn?>>;

/// <summary>The part of an amendment's difference no payment has returned yet.</summary>
/// <param name="Sequence">The newest payment to ask for it.</param>
public sealed record AmendedReturn(int Sequence, decimal Owed);
