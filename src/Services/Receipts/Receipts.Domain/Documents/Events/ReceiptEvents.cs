using Common.Domain;
using Receipts.Domain.Orders;

namespace Receipts.Domain.Documents.Events;

/// <summary>A receipt was issued; §9.3's mapper publishes it as <c>ReceiptIssued</c>.</summary>
public sealed record ReceiptIssuedDomainEvent(
    OrderId OrderId,
    ReceiptId ReceiptId,
    ReceiptKind Kind,
    DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>A receipt was refused or given up; §9.3's mapper publishes it as <c>ReceiptFailed</c>.</summary>
public sealed record ReceiptFailedDomainEvent(
    OrderId OrderId,
    ReceiptId ReceiptId,
    ReceiptKind Kind,
    ReceiptState Outcome,
    DateTimeOffset OccurredAt) : IDomainEvent;
