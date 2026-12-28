using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Refunds;

namespace Payments.Application.Refunds;

/// <summary>The one place a provider's answer to a refund becomes the refund's status (ADR-258).</summary>
public static class RefundAnswers
{
    /// <summary>Settles an answered refund, or leaves it accepted with a check owed on its payment.</summary>
    /// <remarks>ADR-258: the caller holds the order's lock; a fault never reaches here, being no answer.</remarks>
    public static void Record(Refund refund, RefundResult answer, PaymentIntent intent, DateTimeOffset now)
    {
        refund.Answered();

        switch (answer)
        {
            case RefundResult.Succeeded:
                refund.Succeed(intent.Channel, now, intent.EndedAttempt);
                break;

            case RefundResult.Declined declined:
                refund.Fail(declined.Reason, now, intent.EndedAttempt);
                break;

            // ADR-271: accepted too, with no check owed, since the channel has nobody to ask.
            case RefundResult.AwaitingReport:
                break;

            // Accepted: a notification settles it, or the reconciliation loop where none comes.
            default:
                intent.AwaitRefund(now);
                break;
        }
    }
}
