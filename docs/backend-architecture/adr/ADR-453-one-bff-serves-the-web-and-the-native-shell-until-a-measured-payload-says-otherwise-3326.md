# ADR-453 — One BFF serves the web and the native shell until a measured payload says otherwise (#3326)

**Decision.** `Web.Bff` serves the web client and the native shell alike. There is no mobile BFF and none is planned.
The question is opened again only by a measurement in which both of these hold:

1. On a real phone, with the network throttled to a cellular profile, the products list's 75th-percentile time to a
   rendered list is above two seconds, or its gzip transfer is above 100 kB.
2. A read made for a phone would cut the figure that was crossed by at least half.

Where either fails, the answer is still no. Where both hold, a new ADR decides what to build and supersedes this one.
**Why.** The native shell, which is [§11.2](../11-identity-authorization.md)'s native client, is the web build in a
WebView. It makes the same reads through the same gateway and BFF routes, with the same audience, permissions and wire
types, and adds only the device registration
([ADR-117](ADR-117-a-devices-push-token-is-a-contact-notifications-owns-registered-through-the-bff-and-erased-with-its-subject-474.md)),
which `Web.Bff` already serves. So the two are one client type in the sense of [§10.1](../10-api-gateway.md), and a
second BFF would be a service to deploy, version and keep in step with the first, for a need nobody has measured. The
products list is what is measured because it is the read that carries many rows and images. Both halves are needed
because a slow list that a smaller read would not speed up is a fault of the catalogue or the network, and a BFF mends
neither. Leaving §10.1's diagram to speak for itself was rejected: a box with no decision behind it is asked about
again each time a native screen is slow.
**Consequences.** Nothing has been measured yet, and no gate or alert watches these figures: somebody has to take a
phone and run the test. The edge offers Brotli beside gzip
([ADR-020](ADR-020-the-edge-compresses-over-tls-and-says-so.md)), so that run has to ask for gzip to compare with the
threshold. The products list is Catalog's own read and not a BFF's, and its `limit` already lets a phone ask for fewer
rows, so crossing the threshold opens the question and does not settle it in favour of a BFF. The threshold covers one
read, so a case made on another screen has to amend this ADR first. The figures are a choice and not a measurement.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
