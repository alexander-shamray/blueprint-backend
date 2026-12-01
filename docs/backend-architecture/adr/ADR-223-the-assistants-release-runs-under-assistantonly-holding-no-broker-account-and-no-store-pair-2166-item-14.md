# ADR-223 — The assistant's release runs the BFF host under Assistant:Only, holding no broker account and no store pair, amending ADR-153 (#2166 item 14)

**Decision.** The `web-bff-assistant` release runs the BFF host with
`Assistant:Only` true, which the library chart renders as `Assistant__Only`
beside `Assistant__Provider` whenever `assistant.enabled`, and so on that
release alone. Under it the host registers neither ADR-051's projection
handlers nor the bus that feeds them, registers no upload signer, and maps its
health routes
and the assistant's and nothing else (`AssistantOptions.ServesAlone`, read in
`Program.cs`). The release's chart therefore declares `broker.enabled: false`
and `objectStore.enabled: false`, the library's object-store allow-list names
`web-bff` and `catalog` only, and its network policy has no broker egress. It
keeps the two of `web-bff`'s credentials its tools use: the client the pricing
and stock hops present
([ADR-154](ADR-154-the-assistant-reads-whether-a-product-is-in-stock-through-an-inventory-grpc-hop-1452.md)),
and the runtime login the order tools read the projection with. This amends
[ADR-153](ADR-153-the-deployed-bff-runs-the-assistant-on-a-single-replica-release-behind-its-own-gateway-route-1451-amending-adr-151-and-adr-065.md)'s
sentence that the release uses that host's client, database and broker
accounts, the store allow-list it widened, and the notes it left on ADR-065's
egress row and ADR-125's shared values; the rest of ADR-153 stands.
**Why.** This is the one pod that reads model output and has egress to the
provider, so it is the likeliest to act on text nobody on the platform wrote,
and ADR-153 had it mount every credential `web-bff`'s pod holds only so that
the host would start unchanged. The broker account let it consume the
projection's and erasure's queues as one more competing consumer, and publish
or acknowledge under `bff-svc`'s permissions; the store pair let it sign
writes under `uploads/`. No route the gateway sends it reached either. A
switch the host reads before it builds its container is the smallest change
that removes both: the projection, its consumers and the upload signer are
registrations, and a release that never registers them needs neither
credential to start.
**Consequences.** The pod still holds `web-bff`'s client secret and runtime
login, so its compromise can still call what that client's grant reaches and
read and write the BFF's whole schema, saved addresses included; and the two
releases still rotate those two together. Giving the release its own client
and a read-only login was the other way, and was not taken here: it is a realm
client, a grant the migrator issues and two Secrets with rotations of their
own, for credentials the release does use, where this record removes the two
it never used. The day that blast radius is judged too wide, those are the
steps. The release now consumes nothing, so its descriptor declares no
`consume` signal and argues a `consumeExemption`, and its shared values with
`web-bff` no longer name the broker's Secret or the store. Smoke holds a chart
that owns the provider to declare no broker only while the host's `Program.cs`
still reads the switch, so removing it brings the broker check back. A route
the BFF gains is served by the main release alone, which is what the gateway
already sends it, and the release's readiness is its SQL check without the
bus's.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
