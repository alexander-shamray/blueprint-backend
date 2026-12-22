# ADR-351 — The assistant proposes a cart and the host prices it, and only the customer's own request changes one (#2509), amending ADR-149, ADR-151 and ADR-208

**Decision.** The assistant gains two tools, both read-only under the core's
`ToolPolicy`. `search_products` finds products on sale by a few words.
`propose_cart` takes products and quantities from the model and answers with a
proposal the host has priced, at most `CartProposal.MaxLines` products. The
proposal is refused whole, naming the products, where one is not sold in the
currency or a quantity is one an order would refuse.

Nothing on the assistant's side can change a cart. A customer accepts by the
request their own client then sends, under their own token, to the cart's
existing route, once for each line
([E.6.19](../appendix-e-reference-domain.md#e619-the-assistants-cart-proposal)).
A quantity is what the cart's line becomes, as that route has it.

The core's `ToolOutcome` gains `Shown`, a part of a result the host shows the
client. The `tool_finished` event and the conversation read carry it as
`result`, and leave the member out where a tool shows nothing, so the protocol
[ADR-149](ADR-149-the-ai-assistants-core-and-its-adapter-are-two-building-blocks-this-repository-publishes-as-nuget-packages-1346.md)
publishes only gains a member. It is not redacted, since the caller alone reads
it. It is counted in what the caller may hold, for the conversation read holds
it again, and the tool that makes it bounds it, not `MaxToolResultChars`
([ADR-208](ADR-208-the-assistant-core-bounds-each-callers-held-history-by-characters-giving-adr-205s-4gi-a-bound-to-hold-1980.md)).

Both tools use the pricing hop `get_product` uses, under the host's own
credentials. `pricing.proto` gains `SearchPrices`, which matches as the public
listing's search does
([ADR-306](ADR-306-the-product-search-is-an-in-memory-index-in-each-catalog-replica-2500.md))
and answers with the rows `GetPrices` answers with, the newest product first.

**Why.**
[ADR-151](ADR-151-the-web-bff-hosts-the-ai-assistant-for-signed-in-customers-1347.md)'s
assistant reads text nobody on the platform wrote: a product's name, a
customer's message. A tool that wrote to a cart would put a stranger's product
name one step from a customer's basket, and it would need the customer's token,
which a turn outlives. So the writer is the client, after the customer has seen
the proposal, and the pod that talks to the model provider holds no credential
that could write to a cart.

Two other ways to accept were open. A route of the BFF's that applies a held
proposal would be a new hop to Ordering from that pod and a store of proposals
beside the conversation. A route of Ordering's that takes every line at once
would be one request where this is several, but the cart has a route that sets a
line, and a repeat of it changes nothing.

The client reads the proposal from the host and not from the model's words,
because a model can misquote a price. A client tool that the model hands the
lines to has the same fault.

The search is a method of the pricing contract and not a contract of its own,
because its answer is prices: one service, one client and one resilience budget
on a hop that exists, with no port or network rule to add. The public listing
over HTTP would need both.

**Consequences.** A proposal is stale from the moment it is made. The price a
customer pays is Ordering's, read from its own projection, and a product may be
sold out or withdrawn before they accept. The proposal's total is the goods
alone, so the cart shows more once delivery is added.

Accepting is not atomic. A client that stops half-way leaves half a proposal in
the cart, and each request is priced by itself, which an external pricing
service hears once the cart has a destination
([ADR-349](ADR-349-the-cart-is-a-module-inside-ordering-priced-as-the-order-is-and-named-by-its-version-2501.md)).
`CartProposal.MaxLines` bounds both.

The assistant cannot see the cart. It proposes the quantity a line becomes
without knowing what it is, unless the client says so in the turn's context,
and it cannot propose to take a product out.

The search prices the newest `SearchPricesHandler.MaxLimit` matches and looks no
further, so in a catalogue of several currencies a common word may find nothing
in one of them although an older product matches.

The provider is now shown the products a search finds and the proposal, which
says what a customer may be about to buy. Nothing here tells it whether they
accepted, but a client that puts the cart's lines in a turn's context shows it
those. What a tool shows is held twice in the replica's memory, for the model
and for the client.

The scripted provider of Development calls no tool, so a client's end-to-end
run against Compose meets no proposal
([ADR-156](ADR-156-the-bffs-assistant-gains-a-keyless-scripted-provider-for-development-1484-1485.md)).
While a release rolls out, a Catalog older than the BFF answers a search with
`Unimplemented`, which the model reads as `catalog_unavailable`.

**Amended by
[ADR-365](ADR-365-the-assistant-reads-what-its-customer-buys-regularly-from-ordering-under-the-token-that-started-the-turn-2510.md)**,
under which the pod does hold the customer's own token while a turn runs, for
one read of Ordering, and that token could write to their cart. No tool writes,
so the assistant still changes none.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
