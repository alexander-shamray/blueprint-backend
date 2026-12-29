namespace Payments.Application.Channels.GetPaymentChannels;

/// <summary>A channel an order may name at checkout.</summary>
/// <param name="Name">What the order's <c>paymentChannel</c> carries; an identifier, not a text to show.</param>
/// <param name="IsDefault">Whether an order that names none is paid through this one.</param>
/// <param name="OnDelivery">Whether the money is collected on delivery (ADR-271).</param>
public sealed record PaymentChannelView(string Name, bool IsDefault, bool OnDelivery);
