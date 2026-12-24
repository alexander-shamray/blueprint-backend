# ADR-384 — The edge admits a packaged app's custom-scheme origin, at localhost alone (#2956), amending ADR-046

**Decision.** `Gateway.Api` admits a `Cors:Origins` entry whose scheme is
neither `http` nor `https` when the entry is exactly that scheme, `://` and
`localhost`, in lowercase and with no port. Every other entry is judged as
before, by its equality with the canonical origin, and the check stays one
equality ([§4.2](../04-solution-structure.md)). The gateway's chart holds a
custom scheme to the same form at render. An admitted origin joins the same
policy as the web origins, `AllowCredentials()` included. Compose lists the
iOS client's origin in a change after this one, once `main` has published a
gateway that admits it.
**Why.** [ADR-046](ADR-046-each-client-declares-a-browser-origin-and-the-gate-asserts-the-shape.md)
left the gateway hop open between relaxing this guard and
`iosScheme: 'https'` in the client's repository, and the second is not
available: Capacitor's
[configuration reference](https://capacitorjs.com/docs/config) says `iosScheme`
cannot be a scheme WKWebView already handles, naming `http` and `https`, and
WebKit throws when a handler is registered for one. So a packaged iOS build
signed in and could then call nothing here. Pairing such an origin with
credentials grants no web page anything: a site is served over `http` or
`https` and cannot present another scheme, and an entry names one origin
exactly. Another app on the device may use the same scheme and send the same
origin, but its WebView has its own storage, so it holds none of this app's
tokens, and an app's native code was never bound by CORS. The gateway reads its
caller from a bearer token and sets no cookie, so there is no ambient
credential for the pairing to expose. The scheme is not pinned to
`capacitor`, since the client's repository chooses it and this one cannot see
the choice, which is ADR-046's own reason for keeping values out of the realm
gate. The host is pinned, because Capacitor serves the page from `localhost`
unless told otherwise and advises keeping it, and because it is what still
refuses `htps://shop.example.com`: admitting any scheme at any host would turn
a misspelt web origin from a failed start into a browser error.
**Consequences.** The order holds for any later origin rule too: a sibling's CI
starts the Compose model on the images `main` has published
([ADR-331](ADR-331-a-compose-model-starts-on-the-images-already-published-and-a-smoke-leg-holds-it-2720.md)),
so a model naming an origin the published gateway refuses stops that stack. A
client that changes Capacitor's `hostname` cannot be listed until this rule
moves again. A misspelt scheme at `localhost` starts, and shows only as a
refused preflight. The realm gate still admits a custom scheme at any host, so a
realm may hold an origin this host would refuse. A listed origin is not evidence
that the app sends it: no iOS device was used here, and the round trip from a
packaged build stays the client repository's to prove, as ADR-046 says of the
realm. Should the gateway ever authenticate by cookie, the argument for pairing
these origins with credentials has to be made again.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
