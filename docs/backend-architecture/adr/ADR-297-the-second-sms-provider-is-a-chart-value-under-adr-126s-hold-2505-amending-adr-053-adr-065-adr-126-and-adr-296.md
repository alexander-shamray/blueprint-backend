# ADR-297 — The second SMS provider is a chart value under ADR-126's hold (#2505), amending ADR-053, ADR-065, ADR-126 and ADR-296

**Decision.** **Notifications' chart names the second SMS provider by
`sms.fallback.baseUrl`, which it ships empty, and by
`sms.fallback.apiKeySecretRef` the Secret holding the key that provider knows
the worker by**, `notifications-sms-fallback` by default. An address renders
`Sms__Fallback__BaseUrl`, HTTPS as `commerce.requireUrl` holds every third
party's, mounts `Sms__Fallback__ApiKey` from that Secret and opens an egress
rule to `networkPolicy.smsFallback`, on the port the address dials unless one
is stated, as
[ADR-065](ADR-065-every-workload-is-fenced-by-a-default-deny-networkpolicy.md)
reads every third party's. Empty, none of the three renders and the worker
hands no text on, as
[ADR-296](ADR-296-a-text-the-first-sms-provider-reports-failed-is-handed-to-a-second-under-the-same-id-2505-amending-adr-052-adr-270-and-adr-294.md)
says. The render refuses a second with no first, which the worker refuses to
start with, and the `sms` block's refusal on any other chart
([ADR-285](ADR-285-an-sms-provider-is-a-chart-value-and-a-conformance-image-holds-the-connector-2505.md))
covers the second's keys too.
**The notifications descriptor holds `sms.fallback.baseUrl` empty** under
[ADR-126](ADR-126-the-rollout-keeps-a-values-path-empty-while-either-track-serves-a-revision-older-than-the-one-its-descriptor-names-1059.md),
a third path beside `push.apps` and `sms.baseUrl`, until
`be39726f0344b9811641979de3487b2ca2799c81`, the last commit of the pull
request that added the hand-on. A worker from before it reads neither key and
ends a handed-on text on the first provider's word.
**Why.** ADR-296 left both keys to the environment for the hold's sake, an
exception to [§15.3](../15-cicd-deployment.md)'s rule that a key joins a chart
when its host's code reads it, and the exception ended once a commit on `main`
could be named. The tip is named rather than an earlier commit of that pull
request for ADR-285's reason: the commits reached `main` together, and naming
the tip only ever refuses more. The second has a Secret and a peer of its own
rather than sharing the first's: two providers are two third parties, each
issuing its own key, and one rule naming both peers would let the worker reach
either on the other's port. The chart does not refuse the first's address
named again, which the worker does: the worker compares parsed addresses, and
a comparison of the chart's strings would differ from it on a trailing slash
or a host's case.
**Consequences.** **The second provider is named in a later rollout than the
release that carries this chart**, once a release from the hand-on onward is
the stable track, and from then on
[ADR-127](ADR-127-a-release-does-not-roll-back-across-a-revision-its-descriptor-holds-a-value-empty-until-1060.md)
refuses a rollout to a tag older than that commit, so a return past it is
ADR-127's operator change outside `deploy.yml`. **ADR-296's exception
ends**: the second is named by a chart value under
[ADR-053](ADR-053-a-jurisdiction-is-a-value-the-deployment-is-given.md)'s
rule 3, and no environment key remains for a deployment to set by hand. **A
deployment pays a second Secret and a second egress rule only when it names a
second provider**; one that names none renders exactly what it did.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
