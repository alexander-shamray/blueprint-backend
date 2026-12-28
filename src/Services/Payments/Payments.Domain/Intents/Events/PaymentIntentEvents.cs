using Common.Domain;
using Payments.Domain.Orders;

namespace Payments.Domain.Intents.Events;

/// <summary>Raised when a <see cref="PaymentIntent"/>'s order may go ahead.</summary>
/// <param name="OnDelivery">Nothing is held, and the money is collected on delivery (ADR-271).</param>
/// <param name="Sequence">Zero for the order's first payment (ADR-372).</param>
public sealed record PaymentAuthorisedDomainEvent(
    OrderId OrderId,
    string Reference,
    decimal Amount,
    string Currency,
    DateTimeOffset OccurredAt,
    bool OnDelivery = false,
    int Sequence = 0) : IDomainEvent;

/// <summary>Raised when a provider reports a payment its order's cancellation had already ended (ADR-241).</summary>
public sealed record PaymentReportedAfterCancellationDomainEvent(
    OrderId OrderId,
    string Reference,
    DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>Raised when a <see cref="PaymentIntent"/> is created declined.</summary>
/// <param name="Sequence">Zero for the order's first payment (ADR-372).</param>
public sealed record PaymentDeclinedDomainEvent(
    OrderId OrderId,
    string Reason,
    DateTimeOffset OccurredAt,
    int Sequence = 0) : IDomainEvent;

/// <summary>Raised when an authorised <see cref="PaymentIntent"/>'s money is taken (ADR-257).</summary>
/// <param name="Amount">What was taken, which may be less than what was held.</param>
/// <param name="Sequence">Zero for the order's first payment (ADR-372).</param>
/// <param name="Returning">How much of it a refund saved with the capture gives back (ADR-399).</param>
public sealed record PaymentCapturedDomainEvent(
    OrderId OrderId,
    string Channel,
    string Reference,
    decimal Amount,
    string Currency,
    DateTimeOffset OccurredAt,
    int Sequence = 0,
    decimal Returning = 0m) : IDomainEvent;

/// <summary>Raised once when a capture of a <see cref="PaymentIntent"/> is refused for good (ADR-257).</summary>
/// <param name="Sequence">Zero for the order's first payment (ADR-372).</param>
public sealed record PaymentCaptureFailedDomainEvent(
    OrderId OrderId,
    string Reason,
    DateTimeOffset OccurredAt,
    int Sequence = 0) : IDomainEvent;

/// <summary>Raised when a pending <see cref="PaymentIntent"/> first waits on its customer (ADR-248).</summary>
/// <param name="Sequence">Zero for the order's first payment (ADR-372).</param>
public sealed record PaymentActionRequiredDomainEvent(
    OrderId OrderId,
    string Kind,
    DateTimeOffset ExpiresAt,
    DateTimeOffset OccurredAt,
    int Sequence = 0) : IDomainEvent;

/// <summary>Raised once an ended attempt is settled: nothing is held, and nothing is taken without going back.
/// </summary>
public sealed record PaymentAttemptEndedDomainEvent(OrderId OrderId, int Attempt, DateTimeOffset OccurredAt)
    : IDomainEvent;
