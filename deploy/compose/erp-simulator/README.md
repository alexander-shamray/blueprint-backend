<!-- Removed with: Exchange -->
# ERP simulator

An ERP behind its connector, simulated: the program in
[`tools/erp-simulator/`](../../../tools/erp-simulator/), which
`docker-compose.external-erp.yml` builds from the Dockerfile here. It serves
[the neutral ERP exchange protocol](../../../docs/protocols/erp-exchange-v1.yaml),
which is the specification; this file is what a person at the keyboard needs.

It is a program and not a set of mappings, as the other simulators are, because
a stock figure states the last sale it counts and a mapping's answer is made of
its own request alone.

The same file points Exchange at it
([ADR-368](../../../docs/backend-architecture/adr/ADR-368-exchange-reads-an-erp-page-by-page-and-hands-each-record-to-its-owner-2499.md)),
so it is added to the whole stack:

```bash
docker compose -f deploy/compose/docker-compose.yml -f deploy/compose/docker-compose.external-erp.yml up -d --build --wait
curl -H 'Authorization: Bearer any' http://localhost:5196/v1/products
```

Products and prices arrive by themselves. Stock is read for a location whose
code is one below and whose stock source is `External`, which a person sets
under `inventory:admin`. `GET http://localhost:5114/v1/exchange/status` and
`/v1/exchange/refusals`, under `exchange:admin`, say what has arrived and what
was refused; `demo` holds both permissions.

An order filled from such a location is sent as a sale once it is packed
([ADR-370](../../../docs/backend-architecture/adr/ADR-370-exchange-sends-each-packed-sale-to-the-erp-in-its-locations-lane-and-settles-what-the-figures-count-2499.md)).
`GET http://localhost:5114/v1/exchange/documents` lists the refused ones, each
with `resend` and `close` under its id.

## What it holds

A page has five items at most, so a full read of the products, of the prices or
of `SHOP-1`'s stock has two.

| Product | What it is for |
|---|---|
| `SIM-LAMP` | An ordinary one, whose price changes |
| `SIM-MILK` | Kept in batches: `M-LATER` expires in a month, and `SHOP-1` alone has `M-SOON`, which expires within a day, and `M-PAST`, which has expired. Its name and barcodes change |
| `SIM-APPLE` | Sold by weight, and its stock changes |
| `SIM-NOT-FOR-SALE` | Not for sale |
| `SIM-DELETED` | Deleted |
| `SIM-SAME-BARCODE` | Has `SIM-LAMP`'s barcode, so Catalog refuses it |
| `SIM-REFUSED` | A sale with it is refused, `422` as `other` |
| `SIM-SLOW` | A sale with it is posted at once and answered half a minute later; the same sale sent again is answered at once |
| `SIM-NEW` | Not there at first, and no location has any |

| Location | What it is for |
|---|---|
| `SHOP-1` | Has `SIM-LAMP`, `SIM-MILK`, `SIM-APPLE`, `SIM-REFUSED` and `SIM-SLOW` |
| `SHOP-2` | Has `SIM-LAMP` and one batch of `SIM-MILK`, then `SIM-APPLE` too |
| `SIM-DOWN` | Answers every request `503` |

The changes happen once, just before the first read that starts from where a
full one ended. A sale that names a product or a location not above, or a batch
that location does not have, is refused by its own reason.

## What a sale does

An accepted sale lowers the batches it names and takes the rest from the first
to expire, and its number is the `documentsThrough` of every read started after
it. A cancelled one gives its goods back, once.

## An outage

The command above with `pause erp-simulator` in place of `up` and its flags is
an ERP that stops answering, and with `unpause erp-simulator` one that comes
back knowing what it knew. A restart forgets every sale, and a cursor given
before it is answered `410`.

## What it does not do

It adds nothing up, takes any key, and reads only the lines of a sale.
