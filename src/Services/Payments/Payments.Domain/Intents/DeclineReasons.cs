namespace Payments.Domain.Intents;

/// <summary>The reasons of Payments' own; every other decline carries the provider's code.</summary>
public static class DeclineReasons
{
    /// <summary>ADR-049's, and ADR-235's for an order cancelled while its payment was pending.</summary>
    public const string OrderCancelled = "order_cancelled";

    /// <summary>ADR-372's: a supplement whose proposal closed without being applied.</summary>
    public const string ProposalClosed = "proposal_closed";

    /// <summary>The order asked for a channel this deployment does not configure or does not offer (ADR-435).</summary>
    public const string ChannelUnknown = "channel_unknown";

    /// <summary>ADR-413's: an attempt ended for a new amount, for which no decline is published.</summary>
    public const string Repriced = "repriced";

    /// <summary>Why a payment that never had its verdict was ended: a new price, or else a supplement is only waited
    /// for while its proposal is, whatever closed that (ADR-372).</summary>
    /// <param name="recorded">The reason its intent holds.</param>
    public static string Ending(PaymentIntentId payment, string? recorded) =>
        recorded == Repriced ? Repriced : payment.IsSupplement ? ProposalClosed : OrderCancelled;

    /// <summary>ADR-234's: money a channel took in one step, returned under an id of its own.</summary>
    public const string OneStepUnsupported = "one_step_unsupported";

    /// <summary>ADR-241's: a channel reported a decline and gave no code of its own.</summary>
    public const string DeclinedByProvider = "declined_by_provider";

    /// <summary>ADR-271's: nothing was collected on delivery, and the report gave no code of its own.</summary>
    public const string RefusedOnDelivery = "refused_on_delivery";

    /// <summary>ADR-271's: less was collected on delivery than the order came to.</summary>
    public const string CollectedShort = "collected_short";

    /// <summary>ADR-322's: the order was amended to less than was captured, and the difference goes back.</summary>
    public const string OrderAmended = "order_amended";
}
