# ADR-365 — The assistant reads what its customer buys regularly from Ordering, under the token that started the turn (#2510), amending ADR-023, ADR-065, ADR-151, ADR-154, ADR-351 and ADR-353

**Decision.** The BFF's assistant gains `list_regular_purchases`, a read tool
that answers what its customer buys regularly, the profile of
[ADR-353](ADR-353-ordering-derives-what-a-customer-buys-regularly-from-their-own-orders-and-they-may-switch-it-off-2510.md).
It calls Ordering, which serves `regular_purchases.proto` on the gRPC port it
already has, through `RegularPurchasesHop`, on the budget of the stock hop. The
request names nobody. Ordering answers for the subject of the token, under the
permission its HTTP read of the same profile asks for, and dispatches the same
query.

The token is the customer's own. `TurnCredential` takes the `Authorization`
header of the request that starts a turn, holds it in the turn's flow of
execution and nowhere else, and `TurnCredentialHandler` puts it on this call
alone. It is never stored, renewed or logged, another conversation cannot read
it, and it is gone when the turn ends. Once [§11.3](../11-identity-authorization.md)
no longer accepts it, Ordering refuses it, the tool answers `sign_in_expired`,
and the customer sends the message again. The assistant's other calls to the
platform's services, for prices and stock, stay on this host's client
credentials.

The model is shown at most `RegularPurchaseList.MaxProducts` products, what is
running out first, with a count of the rest. The host's instructions have it
read the profile when the customer asks for it, say that the dates are
estimates, never say what the purchases suggest about the customer's health,
household or habits, and leave a profile that is switched off alone.
**Why.** [ADR-151](ADR-151-the-web-bff-hosts-the-ai-assistant-for-signed-in-customers-1347.md)
kept the customer's token out of a turn because it was neither in reach nor
alive long enough, and nothing needed it: the projection answers by subject, and
a price or a stock flag is nobody's. A profile is one customer's and lives in
Ordering, so somebody has to say whose it is. The customer's token says it in
the one form Ordering can check.

The other way was a permission for the BFF's service account to read any
customer's profile by id, which is how the platform's workers read an address.
Whoever stole that one secret could then read what every customer buys, and
Ordering would take the BFF's word for whom it asks. It would also be a grant in
the realm for one question. Projecting the profile into the BFF was rejected as
well: a second copy of a profile is a second place to erase it from and to keep
when the customer switches it off.

[§11.5](../11-identity-authorization.md) warns against a user's token in a
background operation, for three reasons, and none holds here. The token expires,
and here that is an answer the customer can act on, seconds into a turn they are
watching. It carries the wrong permissions, and here it carries the one the site
itself reads the same list under, beside the customer's others, which the next
section counts as a cost. It makes the audit trail lie, and here the customer
asked. A turn has left its request but not its customer: that is the line, and
work nobody is waiting for stays on the wrong side of it.
**Consequences.** What a customer buys again and again reaches the model
provider. It can hint at an illness or a child, which is why the model is told
to read it only when asked and never to infer from it. Both are requests to a
model and no guarantee, and what does hold is that a customer who switched the
profile off has nothing there to show. `docs/personal-data.md` names it in both
rows.

The replica holds the customer's whole access token for as long as a turn runs,
and that token could change their cart or place an order. So
[ADR-351](ADR-351-the-assistant-proposes-a-cart-the-host-prices-it-and-only-the-customers-own-request-changes-one-2509.md)'s
sentence that the pod which talks to the model provider holds no credential that
could write to a cart stops being true during a turn. What keeps the assistant
from writing is narrower now: no tool writes, and the token goes on one client
whose service has one method, a read. The network adds nothing to that. A host
answers its HTTP routes on its `grpc` port too, so the edge below admits the pod
to all of Ordering's, and whoever took over the pod could use the tokens of the
turns then running, each worth nothing once §11.3 stops accepting it. The token
passed through that process already, as the gateway forwarded it, so what is new
is the time and not the place.

`ordering-api` admits `web-bff-assistant` on `grpc` and that release's egress
names it. The main `web-bff` release takes neither, since the assistant is off
there, so turning it on there is a change to both charts. The `bff` filter names
`Ordering.Api/Protos`, which the BFF's image now copies, and
`RegularPurchasesContract` is linked into Ordering's suite as the other two are
into their owners'.

Ordering rolls out before the BFF, as a new method requires. Until it has, and
through any outage of it, the tool answers `ordering_unavailable` and the rest
of the assistant is untouched, Ordering being no part of the BFF's readiness.
The call is made inside a turn, on no request path, so it spends no hop of
[§9.7](../09-messaging.md)'s budget, and Ordering calls nobody to answer it.

**Note, 2026-12-23.** A host's `grpc` port now answers its gRPC methods alone
([§9.7](../09-messaging.md)), so the edge admits the pod to Ordering's and to
none of its HTTP routes. The network does add that much to the token's narrow
client.

**Amended by
[ADR-369](ADR-369-a-customer-scans-their-fridge-frame-by-frame-and-no-photo-is-stored-or-enters-a-conversation-2511.md)**:
opening a scan of a fridge makes the same call, on the request that opens it,
and the names of what the customer buys regularly then go to the provider with
each frame. This record is otherwise unchanged.

**Amended by [ADR-454](ADR-454-the-bff-keeps-a-services-part-in-files-of-its-own-3032-amending-adr-443.md)**: the tool is
`RegularPurchasesTool`, and it goes with Ordering, as the hop and the handler
do. The hop's budget is `AssistantHop`'s, its numbers unchanged.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
