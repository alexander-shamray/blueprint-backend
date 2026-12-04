namespace Payments.Application.Intents.GetPaymentAction;

/// <summary>The action as its payer reads it; its value lets a bearer pay, so it prints without it (ADR-235).</summary>
public sealed record PaymentActionView(string Kind, string Value, DateTimeOffset ExpiresAt)
{
    public override string ToString() => $"{nameof(PaymentActionView)} {{ Kind = {Kind}, ExpiresAt = {ExpiresAt:O} }}";
}
