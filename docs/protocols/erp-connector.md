<!-- Removed with: Exchange -->
# Being the platform's ERP connector

A deployment names its connector by `Exchange__Mode` as `Http`, with
`Exchange__BaseUrl` and `Exchange__ApiKey`, and says whose the products are by
`Exchange__Seller`
([ADR-367](../backend-architecture/adr/ADR-367-an-erps-connector-serves-a-neutral-exchange-protocol-and-the-platform-polls-it-2499.md),
[ADR-368](../backend-architecture/adr/ADR-368-exchange-reads-an-erp-page-by-page-and-hands-each-record-to-its-owner-2499.md)).
Exchange's chart takes them as `erp.baseUrl`, `erp.apiKeySecretRef` and
`erp.seller`, with the connector's peer in `networkPolicy.erp`, and renders the
mode from the first. The address and the key are held to
[the rules every protocol here shares](README.md#the-address-and-the-key).

**A connector that offers stock offers documents too.** One that answers
`documents` as `false` is sent no sale: the sales of its locations wait, each
asked for again at the pace a failure is, and the goods stay committed
([ADR-370](../backend-architecture/adr/ADR-370-exchange-sends-each-packed-sale-to-the-erp-in-its-locations-lane-and-settles-what-the-figures-count-2499.md)).

**The platform polls, and a connector never calls it.** A connector that is
down is a read that failed, and is asked again from the cursor held. How often,
and how much of an answer is read, are the document's `x-caller`.

**What a connector has to be able to say is `documentsThrough`**: the last sale
a stock figure already counts. The platform goes on subtracting every sale after
that one, so a number too high sells goods twice and one too low hides them. A
connector that cannot say it offers no stock flow.

**A sale is sent once, when its order is packed**, with what was packed. An
order cancelled before that is never heard of, and one cancelled after is a
status of its document. A connector remembers a location's numbers, with what
each came to, for as long as the ERP keeps the sale.

**One location is sent one thing at a time**, its documents by number and then
the statuses it is owed. Numbers may have gaps: a document refused before it was
sent took one.

**There is no conformance suite**: `tests/ErpSimulator.Tests` holds the simulator
to the document, and the document's widths and page sizes to the imports a page
is handed on to.
