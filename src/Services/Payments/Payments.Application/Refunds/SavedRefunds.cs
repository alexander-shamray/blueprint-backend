using Common.Application;
using Payments.Application.Refunds.AskSavedRefund;

namespace Payments.Application.Refunds;

/// <summary>Asks for every refund an order's units saved, a unit each, once those units committed (ADR-406).</summary>
internal static class SavedRefunds
{
    /// <exception cref="PaymentMismatchException">A provider refused a refund's id as another request's, which no
    /// retry mends; thrown once the others are asked for.</exception>
    public static async Task AskAsync(IDispatcher dispatcher, Guid orderId, CancellationToken ct)
    {
        List<Guid> refused = [];
        string? fault = null;

        // Each answer settles a refund's row or adds it to the refused, so the loop ends.
        while ((await dispatcher.SendAsync(new AskSavedRefundCommand(orderId, [.. refused]), ct)).Value is { } asked)
        {
            if (asked.Fault is null)
                continue;

            refused.Add(asked.RefundId);
            fault ??= asked.Fault;
        }

        if (fault is not null)
            throw new PaymentMismatchException(fault);
    }
}
