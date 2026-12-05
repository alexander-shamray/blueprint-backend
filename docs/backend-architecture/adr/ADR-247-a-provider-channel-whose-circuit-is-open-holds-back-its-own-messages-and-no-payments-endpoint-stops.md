# ADR-247 — A provider channel whose circuit is open holds back its own messages, and no Payments endpoint stops, amending ADR-070 and ADR-234

**Decision.** A call that a channel's open circuit refuses unsent throws
`PaymentChannelCircuitOpenException`, naming the channel, and Payments'
provider endpoints redeliver that message through the broker after
`ProviderChannelRedelivery.RedeliveryDelay` rather than retry it in
memory, up to `ProviderChannelRedelivery.RedeliveryLimit` times, after which
it faults for a person. `ProviderChannelRedelivery` replaces
`ProviderKillSwitch`, MassTransit's kill switch, and no Payments endpoint
stops on a provider outage, so a healthy channel's messages are consumed
while another channel's wait.
A channel's circuit counts a refused credential, a 401, as it counts an
outage. A fault on a channel whose circuit is closed keeps
[§9.8](../09-messaging.md)'s ladder, as before.
**Why.** Each channel has its own pipeline and circuit
([ADR-234](ADR-234-a-payment-provider-is-a-named-channel-behind-one-port-and-the-neutral-protocol-is-versioned-adding-to-adr-055.md)),
but the kill switch was one per endpoint and counted every channel's faults,
so one provider's outage stopped the work of every other (#2322). A
MassTransit kill switch can only stop an endpoint, and the channel is known
only once the handler has read the payment, so the trip has to happen where
the channel is known: the circuit is already that signal, one per channel,
and a refused call costs nothing to redeliver. Redelivery holds no endpoint
slot while it waits, which the stop gave too.
**Consequences.** Where
[ADR-070](ADR-070-payments-calls-its-provider-inside-its-consumers.md)
says the kill switch stops the endpoint so the rest of the queue waits, a
channel's messages now wait one by one in the broker's delayed exchange, and
the queue is never stopped; correctness is still chosen over availability.
ADR-234's last consequence is resolved. The comparisons
[ADR-113](ADR-113-an-operator-switches-a-receive-endpoint-or-a-worker-off-from-a-file-that-reloads-and-no-feature-flag-library-is-adopted-954.md)
and
[ADR-218](ADR-218-a-provider-call-inside-the-lock-is-bounded-against-the-connection-pool-2211-amending-adr-049.md)
draw with `ProviderKillSwitch` describe a stop that no longer happens. A
provider outage no longer leaves the bus check Degraded. The messages that
fault before a circuit opens still reach the error queue, as some did before
the old switch tripped, and a channel still down after the limit faults the
rest, which is an hour's outage made a person's to replay. A message that
waited for its order on `payments-commands` and then for its channel shares
one redelivery count, so the channel's limit is that much shorter for it.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
