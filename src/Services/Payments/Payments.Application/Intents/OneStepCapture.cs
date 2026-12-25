using Microsoft.Extensions.Logging;
using Payments.Application.Orders;
using Payments.Domain.Intents;

namespace Payments.Application.Intents;

/// <summary>Says when a payment taken in one step came to more than its order does (ADR-387).</summary>
/// <remarks>Only a channel that stated it holds is asked for a margin above the total (ADR-315).</remarks>
internal static class OneStepCapture
{
    // An error: the difference is the customer's, and a person refunds it.
    private static readonly Action<ILogger, Guid, decimal, decimal, Exception?> TakenAboveTotal =
        LoggerMessage.Define<Guid, decimal, decimal>(
            LogLevel.Error,
            new EventId(1, nameof(TakenAboveTotal)),
            "Order {OrderId} was charged {Taken} in one step, above the {Total} due, by a channel that holds.");

    public static void Check(ILogger log, PaymentIntent intent, PaymentOrderRecord? record)
    {
        if (!intent.Id.IsSupplement &&
            intent.CapturedAmount is { } taken &&
            record?.TotalAmount is { } total &&
            PaymentAmounts.AtExponent(total, intent.Currency) is var due &&
            taken > due)
        {
            TakenAboveTotal(log, intent.Order.Value, taken, due, null);
        }
    }
}
