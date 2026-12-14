# ADR-343 — A key with a default in code may stay out of the charts until a deployment needs another value (#2766)

**Decision.** [§15.3](../15-cicd-deployment.md)'s rule that a key joins a chart
when a host's code reads it has a second standing exception beside the seed key.
**A key whose options type holds a default a deployment can run on may stay out
of every chart until a deployment needs another value**, and the host runs on
the default. The change that first needs another value in a cluster adds the key
to the chart, so a deployment states it in its values file and never as an entry
set by hand on the workload. A key that only the deployment can answer is not
one of these, even where the host starts without it: an address, a credential, a
list of apps or of routes, or a jurisdiction's table joins a chart when its code
reads it, and until it does the record that adds it names the exception.
The levers
[ADR-128](ADR-128-the-sagas-five-timeout-delays-are-options-bound-from-configuration-1072.md)
and
[ADR-157](ADR-157-the-gateways-budgets-and-the-workers-third-party-pacing-are-options-only-a-stress-override-raises-1488.md)
keep for a developer's stack and a stress run have such defaults too, and this
record moves neither: a Compose override alone sets them and no chart gains
them. [Appendix E.9.5](../appendix-e-reference-domain.md) marks the reference
domain's unrendered keys, the levers among them, *no chart renders it*.
An options type whose keys the exception covers passes
[§15.4](../15-cicd-deployment.md)'s test, that one of its members differs
between environments, before any does: each holds a value a deployment may come
to need otherwise, as
[ADR-252](ADR-252-payments-worker-asks-a-provider-about-unreported-payments-and-may-be-switched-off-amending-adr-104-adr-235-adr-241-and-adr-250.md),
[ADR-260](ADR-260-a-refund-accepted-and-not-settled-within-an-age-is-counted-and-alerted-on-2424-amending-adr-256-and-adr-258.md)
and
[ADR-281](ADR-281-a-payment-on-delivery-nobody-reports-on-is-counted-from-its-opening-and-alerted-on-2533-amending-adr-256-and-adr-271.md)
argue of a provider's read limits, a bank's delay and a slow delivery.
**Why.** Payments' ingress windows, reconciliation paces and log retention and
Ordering's packing step, claim and consent window are read by code and rendered
by no chart, and only the appendix said so. Two other answers were refused. The
rule could have been read as necessary and not sufficient, but five records
([ADR-269](ADR-269-a-deployments-own-route-permissions-are-configuration-2515.md),
[ADR-270](ADR-270-sms-is-a-third-channel-sent-over-a-neutral-protocol-to-a-number-the-customer-cannot-edit-2505-amending-adr-052-and-adr-120.md),
[ADR-296](ADR-296-a-text-the-first-sms-provider-reports-failed-is-handed-to-a-second-under-the-same-id-2505-amending-adr-052-adr-270-and-adr-294.md),
[ADR-297](ADR-297-the-second-sms-provider-is-a-chart-value-under-adr-126s-hold-2505-amending-adr-053-adr-065-adr-126-and-adr-296.md)
and
[ADR-337](ADR-337-an-order-line-keeps-the-tax-it-bears-at-a-rate-from-the-deployments-own-table-2492.md))
each call an unrendered key an exception to it, and under that reading a
provider's address could stay out of its chart with nobody saying so. The charts
could have rendered the keys, but a chart value that repeats the default is a
second owner of it: a later change to the constant would not reach a deployment
whose chart still states the old one. Nothing under `deploy/helm` needs another
value of any of them today.
**Consequences.** A deployment that needs another value waits for a chart change
where a rendered key would be a line in its values file. That includes an
operator whose runbook says to raise an overdue age, and an adopter who turns
the packing step on. That adopter also sizes the despatch timeout, as
[ADR-314](ADR-314-an-order-is-packed-before-it-is-shipped-shipping-creates-its-shipment-on-orderpacked-and-the-packing-step-is-off-by-default-2486.md)
asks, and does it in the constant `OrderFulfilmentSaga.DespatchTimeoutDelay`,
since no chart gains the `Saga` section. Where
[ADR-250](ADR-250-payments-gains-a-worker-host-that-rolls-in-place-and-purges-the-notification-log-amending-adr-153-and-adr-241.md)
and
[ADR-252](ADR-252-payments-worker-asks-a-provider-about-unreported-payments-and-may-be-switched-off-amending-adr-104-adr-235-adr-241-and-adr-250.md)
say that a deployment states a window or a pace, this is how it does so. Nothing
in the build tells a key the exception covers from one a chart forgot: the test
is whether a deployment can run on the default, as against a value only the
deployment can supply, and a reviewer makes it.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
