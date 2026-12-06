using Common.Application;
using Payments.Application.Provider;

namespace Payments.Application.Refunds.RefundPayment;

/// <summary>What a refund command may carry, in one place for the HTTP route's validator and the bus's mapper.</summary>
/// <remarks>ADR-258: the two wires refuse the same things, each in its own way (§9.8, §10.5).</remarks>
public static class RefundPaymentRules
{
    public static bool IsCurrency(string? currency) =>
        currency is { Length: 3 } && currency.All(char.IsAsciiLetterUpper);

    /// <summary>More than nothing, within the column, and whole in the currency's minor units (ADR-067).</summary>
    public static bool IsAmount(decimal amount, string currency) =>
        amount > 0m &&
        amount < PaymentAmounts.Ceiling &&
        PaymentAmounts.ToMinorUnits(amount, currency) is not null;

    /// <summary>Held to what a provider's own code is held to, since it is recorded and sent on (ADR-084).</summary>
    public static bool IsReason(string? reason) =>
        !string.IsNullOrWhiteSpace(reason) && ThirdPartyText.Recordable(reason, ProviderLimits.MaxReasonLength);
}
