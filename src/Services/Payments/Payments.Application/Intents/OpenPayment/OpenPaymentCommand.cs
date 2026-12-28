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
/// <param name="HoldUnknown">Nothing was opened: only the provider says whether a margin is held (ADR-315).</param>
/// <param name="EndIsDue">For an ended attempt: no Start is in flight, so a read made after this misses none.</param>
/// <param name="EndSaid">Its end was said already, so none may be opened for it.</param>
public sealed record OpenedPayment(
    string Channel,
    StartRequest? Start,
    bool Cancelled,
    bool HoldUnknown = false,
    bool EndIsDue = false,
    bool EndSaid = false);
