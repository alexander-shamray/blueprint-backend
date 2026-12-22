using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Domain;
using Payments.Application.Provider;
using Payments.Domain.Refunds;

namespace Payments.Application.Refunds.RefundPayment;

/// <summary>What a refund command may carry, in one place for the HTTP route's validator and the bus mapper.</summary>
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

    /// <summary>No more lines than an order has, each named once, and together no more than the refund.</summary>
    /// <remarks>ADR-361: less is no fault, since a refund may also give back a charge.</remarks>
    public static bool AreLines(IReadOnlyList<RefundLine>? lines, decimal amount, string currency) =>
        lines is null ||
        (lines.Count <= OrderLimits.MaxLines &&
            lines.All(l => IsLine(l, currency)) &&
            lines.Select(l => l.LineId).Distinct().Count() == lines.Count &&
            lines.Sum(l => l.Amount) <= amount);

    // Finer than either column holds is refused: SQL Server would round it and say nothing. A JSON null is a line too.
    private static bool IsLine(RefundLine? line, string currency) =>
        line is not null &&
        line.LineId != Guid.Empty &&
        line.Quantity is > 0m and < PaymentAmounts.Ceiling &&
        decimal.Round(line.Quantity, UnitsOfMeasure.MaxDecimalPlaces) == line.Quantity &&
        line.Amount is >= 0m and < PaymentAmounts.Ceiling &&
        PaymentAmounts.ToMinorUnits(line.Amount, currency) is not null;

    /// <summary>Held to what a provider's own code is held to, since it is recorded and sent on (ADR-084).</summary>
    public static bool IsReason(string? reason) =>
        !string.IsNullOrWhiteSpace(reason) && ThirdPartyText.Recordable(reason, ProviderLimits.MaxReasonLength);
}
