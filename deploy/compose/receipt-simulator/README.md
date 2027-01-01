<!-- Removed with: Receipts -->
# Receipt simulator

A fiscal channel, simulated: a WireMock.Net server loaded with the mappings
in `mappings/`, which the adapter's own tests and Receipts' Compose unit both
read. It serves
[the neutral receipt protocol](../../../docs/protocols/receipt-v1.yaml), which
is the specification; this file is what a person at the keyboard needs.

## Scripted receipts

A sale is scripted by the name of any one of its products, which a person can
choose when they publish one, and a refund by its amount:

| What the receipt says | Answer |
|---|---|
| a product whose name starts `SIM-REFUSED` | `422`, refused as `unknown-tax-category` |
| a product whose name starts `SIM-DOWN` | `503` |
| a product whose name starts `SIM-SLOW` | a receipt, after Receipts has stopped waiting |
| a product whose name starts `SIM-WAITING` | `202`, at every try |
| a refund of less than the sale that names no line, of an amount whose minor units end 13 | `422`, refused as `refund-by-amount` |
| any other | `201` |

A receipt falls due once its order is packed and paid for, so place an order
for such a product and wait for its despatch. What became of it is the row in
`receipts.Receipts`, and a refused one raises its order for review.

The server keeps no state. A repeat of a key is answered as the first was
because the reference, the link and the code are made of the key, and the
time of issue is the same on every receipt.

## What it does not do

It adds nothing up, checks no figure and takes any key. The link it answers
with leads nowhere.

The server's own view is at `http://localhost:5194/__admin/mappings` and
`/__admin/requests`.
