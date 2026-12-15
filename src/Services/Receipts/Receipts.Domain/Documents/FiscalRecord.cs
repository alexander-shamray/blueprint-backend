namespace Receipts.Domain.Documents;

/// <summary>What a fiscal channel says of a receipt it issued (ADR-357).</summary>
/// <param name="Reference">What the operator calls it, which a refund's receipt names its sale by.</param>
/// <param name="VerificationUrl">Where the customer can check it, if anywhere.</param>
/// <param name="VerificationCode">What a code on a screen or a printout holds, if it has one.</param>
public sealed record FiscalRecord(
    string Reference,
    DateTimeOffset IssuedAt,
    string? VerificationUrl,
    string? VerificationCode);
