using Ordering.Domain.Orders;
using Ordering.Infrastructure.Messaging;
using Payments.Infrastructure.Messaging;
using Payments.Infrastructure.Reconciliation;
using Shouldly;
using Xunit;

namespace Platform.IntegrationTests;

/// <summary>
/// §3.2's coupling of two services' timings, read in the suite that holds both: Payments waits for a missing
/// record at least as long as §9.6's payment timeout.
/// </summary>
public sealed class PaymentWaitTests
{
    [Fact]
    public void Payments_waits_at_least_as_long_as_the_saga_waits_for_it()
    {
        RedeliveryLadder.Total.ShouldBeGreaterThanOrEqualTo(OrderFulfilmentSaga.PaymentTimeoutDelay);
    }

    [Fact]
    public void A_pending_payment_is_overdue_only_past_every_wait_its_order_has()
    {
        // The longest hold, and then a cancellation's wait for the verdict or for the stock, whichever is longer.
        TimeSpan longest = PriceHoldRules.Off.OverallLimit +
            TimeSpan.FromTicks(
                Math.Max(
                    OrderFulfilmentSaga.PaymentTimeoutDelay.Ticks,
                    OrderFulfilmentSaga.ReleaseTimeoutDelay.Ticks));

        ReconciliationMetrics.Overdue.ShouldBeGreaterThan(longest);
    }
}
