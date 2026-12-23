using Common.Application;
using Payments.Application.Provider;
using Payments.Domain.Intents;

namespace Payments.Application.Intents.OpenPayment;

/// <summary>The first unit of an authorisation: commits the pending intent and says what to ask the provider.</summary>
/// <param name="Hold">Whether a channel holds, read by the caller where <see cref="OpenedPayment.HoldUnknown"/>
/// asked (ADR-315).</param>
public sealed record OpenPaymentCommand(
    PaymentIntentId Payment,
    decimal Amount,
    string Currency,
    ChannelHold? Hold = null)
    : ICommand<Result<OpenedPayment>>;

/// <summary>Whether a channel can hold a margin: its provider last stated both
/// <see cref="ProviderCapabilities.HoldBeforeCapture"/> and <see cref="ProviderCapabilities.PartialCapture"/>.
/// </summary>
public sealed record ChannelHold(string Channel, bool Holds);

/// <summary>What the first unit left to do: a <see cref="Start"/> on <see cref="Channel"/>, or nothing.</summary>
/// <param name="Cancelled">The <see cref="Start"/> is for a cancelled intent, issued to be undone (ADR-253).</param>
/// <param name="HoldUnknown">Nothing was opened: the order has a margin, and the amount to ask turns on whether
/// <see cref="Channel"/> holds, which only its provider says (ADR-315).</param>
public sealed record OpenedPayment(string Channel, StartRequest? Start, bool Cancelled, bool HoldUnknown = false);
