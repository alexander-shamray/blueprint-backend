using Common.Domain;
using Payments.Domain.Intents.Events;
using Payments.Domain.Orders;

namespace Payments.Domain.Intents;

/// <summary>§3.2's verdict on one order, created terminal since the provider answers inside the unit.</summary>
public sealed class PaymentIntent : AggregateRoot<OrderId>
{
    public PaymentIntentStatus Status { get; private set; }
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = "";

    /// <summary>The channel the payment was opened on, which every later call for it goes to.</summary>
    public string Channel { get; private set; } = "";
    public string? Reference { get; private set; }
    public string? DeclineReason { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    private PaymentIntent() { }

    private PaymentIntent(
        OrderId id,
        PaymentIntentStatus status,
        decimal amount,
        string currency,
        string channel,
        DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(channel))
            throw new DomainException("A payment intent names its channel.");

        Id = id;
        Channel = channel;
        Status = status;
        Amount = amount;
        Currency = currency;
        CreatedAt = now;
    }

    public static PaymentIntent Authorise(
        OrderId id,
        decimal amount,
        string currency,
        string channel,
        string reference,
        DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(reference))
            throw new DomainException("An authorisation needs the provider's reference.");

        PaymentIntent intent = new(id, PaymentIntentStatus.Authorised, amount, currency, channel, now)
        {
            Reference = reference
        };
        intent.Raise(new PaymentAuthorisedDomainEvent(id, reference, amount, currency, now));
        return intent;
    }

    public static PaymentIntent Decline(
        OrderId id,
        decimal amount,
        string currency,
        string channel,
        string reason,
        DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("A decline needs a reason.");

        PaymentIntent intent = new(id, PaymentIntentStatus.Declined, amount, currency, channel, now)
        {
            DeclineReason = reason
        };
        intent.Raise(new PaymentDeclinedDomainEvent(id, reason, now));
        return intent;
    }
}
