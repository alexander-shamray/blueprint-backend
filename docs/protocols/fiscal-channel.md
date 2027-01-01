<!-- Removed with: Receipts -->
# Being Receipts' fiscal channel

A deployment names the channel that issues its receipts by
`Fiscal__BaseUrl` and `Fiscal__ApiKey`, and the seller they name by
`Fiscal__SellerName` and `Fiscal__SellerTaxId`. Receipts does not start without
all four. Its chart takes them as `fiscal.baseUrl`, the Secret
`fiscal.apiKeySecretRef` names, `fiscal.sellerName` and `fiscal.sellerTaxId`,
and the channel's peers as `networkPolicy.fiscal.to`, and does not render
without them
([ADR-357](../backend-architecture/adr/ADR-357-a-fiscal-channel-issues-each-receipt-over-a-neutral-protocol-asked-by-a-worker-2495.md)).
The address and the key are held to
[the rules every protocol here shares](README.md#the-address-and-the-key).

**A second channel** is `Fiscal__Channels__<name>__BaseUrl` and `__ApiKey`, and
`Fiscal__ByPaymentChannel__<payment channel>` names the one that payment
channel's sales go to. The first is called `default` and takes the rest. A
refund goes where its sale went, and each channel is only ever asked for the
receipts given to it. The chart takes both as `fiscal.channels` and
`fiscal.byPaymentChannel`
([ADR-363](../backend-architecture/adr/ADR-363-a-receipt-goes-to-the-fiscal-channel-its-payment-channel-maps-to-and-a-refund-states-the-lines-it-names-2495.md)).
State the map only once no pod of a version without it is running, and after
this, against Receipts' database:

```sql
UPDATE receipts.Receipts
SET FiscalChannel = 'default'
WHERE FiscalChannel IS NULL
    AND FirstAskedAt IS NOT NULL;
```

**Receipts asks again until it is answered**, for as long as
`Fiscal__GiveUpAge`, whose default is the document's `x-caller` `giveUpAfter`. A
jurisdiction that gives a time limit for a receipt sets it shorter than that
limit, so that a person hears of a receipt while there is time to issue it
another way.

**A connector in front of an operator that takes its time answers `202`** and
is asked again under the same key. It therefore keeps what each key came to.

**There is no conformance suite**: a connector is held to the document by nothing
here (ADR-357).

## Its key

Receipts' one, `receipt:{ReceiptId}`, is repeated from its table and not from a
queue, and a changed one issues a second fiscal receipt for one sale. A release
that changes it is made with the host stopped once no receipt that has been
asked for is still `Pending`.
