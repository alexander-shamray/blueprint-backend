using System.Collections.Frozen;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders;

/// <summary>The wire vocabulary for <see cref="ProposalState"/>, in the packing read and, for an outcome, in
/// <c>OrderAmendmentClosed</c> (ADR-335).</summary>
public static class ProposalStates
{
    public const string Open = "open";

    public const string Accepted = "accepted";

    public const string Declined = "declined";

    public const string Expired = "expired";

    public const string Withdrawn = "withdrawn";

    public const string Cancelled = "cancelled";

    public const string AwaitingPayment = "awaiting_payment";

    public const string Unpaid = "unpaid";

    private static readonly FrozenDictionary<ProposalState, string> ToCodeMap =
        new Dictionary<ProposalState, string>
        {
            [ProposalState.Open] = Open,
            [ProposalState.Accepted] = Accepted,
            [ProposalState.Declined] = Declined,
            [ProposalState.Expired] = Expired,
            [ProposalState.Withdrawn] = Withdrawn,
            [ProposalState.Cancelled] = Cancelled,
            [ProposalState.AwaitingPayment] = AwaitingPayment,
            [ProposalState.Unpaid] = Unpaid
        }.ToFrozenDictionary();

    public static string ToCode(ProposalState state) => ToCodeMap[state];
}
