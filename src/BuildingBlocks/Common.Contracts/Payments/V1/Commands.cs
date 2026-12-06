namespace Common.Contracts.Payments.V1;

/// <summary>No subject: whose instrument is charged is Payments' to derive from its own record (ADR-028).</summary>
public sealed record AuthorisePayment(Guid OrderId, decimal Amount, string Currency);

/// <summary>Takes an authorised payment's money where the final amount is not the order's total (ADR-257).</summary>
/// <remarks>At most what was authorised; a lower amount releases the rest. No subject, as above (ADR-028).</remarks>
public sealed record CapturePayment(Guid OrderId, decimal Amount, string Currency);
