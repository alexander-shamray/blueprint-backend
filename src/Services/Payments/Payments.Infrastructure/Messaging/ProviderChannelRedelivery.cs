using MassTransit;
using Payments.Application.Provider;
using Payments.Infrastructure.Provider;

namespace Payments.Infrastructure.Messaging;

/// <summary>Holds a channel's messages back while its circuit is open; the rest are served (ADR-247).</summary>
/// <remarks>
/// Only <see cref="PaymentChannelCircuitOpenException"/> is redelivered, so a terminal fault, or a fault on a channel
/// whose circuit is still closed, keeps §9.8's ladder. The endpoint never stops, so readiness is not touched.
/// </remarks>
public static class ProviderChannelRedelivery
{
    /// <summary>Past <see cref="ProviderHop.CircuitBreakerBreakDuration"/>, so a redelivery meets a probe.</summary>
    public static readonly TimeSpan RedeliveryDelay = ProviderHop.CircuitBreakerBreakDuration * 2;

    /// <summary>An hour of waits; past it the outage is an incident, and the message faults for a person.</summary>
    public const int RedeliveryLimit = 60;

    public static void Configure(IRetryConfigurator redelivery) => Configure(redelivery, RedeliveryDelay);

    /// <summary>The delay apart, so a suite sees the redelivery without waiting out a break.</summary>
    internal static void Configure(IRetryConfigurator redelivery, TimeSpan delay)
    {
        redelivery.Handle<PaymentChannelCircuitOpenException>();
        redelivery.Interval(RedeliveryLimit, delay);
    }
}
