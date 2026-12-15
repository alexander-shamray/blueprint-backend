# What a customer buys regularly — design

Date: 2026-12-15. Status: decided by the owner on 2026-12-08 on issue #2510,
which has the profile computed for everyone, switched off by the customer, and
reminders sent only to one who opted in, and asks for this design and the code
with no separate approval. Frozen at write time; where this document and the
blueprint disagree, the blueprint wins. The decision is recorded as
[ADR-353](../../backend-architecture/adr/ADR-353-ordering-derives-what-a-customer-buys-regularly-from-their-own-orders-and-they-may-switch-it-off-2510.md).

## 1. Intent

A customer who buys the same milk every week finds it again every week. The
platform has the orders that say so and does nothing with them. This design
derives from them what each customer buys regularly and when it is likely to run
out, shows it to that customer, and lets them act on it.

## 2. Goals and non-goals

**Goals.**

1. For each customer and product: how often it is bought, and an estimate of
   when it runs out, derived from their orders.
2. A read, and one request that puts what is running out in the cart.
3. A reminder to a customer who opted in, and to nobody else.
4. A read for the assistant.
5. A switch that deletes the profile, and a place in the personal-data map and
   in erasure.

**Non-goals.**

- Ordering by itself. The customer places every order.
- Recommending a product the customer has not bought, or comparing customers.
- A model of demand. A seller's forecast is not made from this.
- A setting that turns the profile off for a whole deployment. An adopter whose
  law asks for consent first needs one, and #2510 did not ask for it.

## 3. The profile, its switch and the cart

This is the first part, and the pull request that adds this file carries it
whole. ADR-353 records it and appendix E.6.20 is its contract, so it is not
repeated here. Two other homes were considered:

- **`Web.Bff`**, whose projection already holds the buyer's orders and their
  lines. The cart is Ordering's, so each fill would cross the network to say
  what to fill it with, outside the cart's transaction.
- **A service of its own.** It would be another holder of who bought what, and
  would ask Ordering's cart for every fill.

## 4. The reminder

This is the second part, not built. These points are settled here.

1. **Opt-in is Notifications' own.** Every topic there is a service topic today,
   which is on until it is turned off. The reminder is the first of another
   class, off until the customer turns it on in the preferences they already
   have, and `ConsentVocabulary` asks for an ADR before such a class is added
   ([ADR-120](../../backend-architecture/adr/ADR-120-channel-preferences-are-a-consent-journal-notifications-keeps-per-subject-topic-and-channel-and-an-erasure-anonymises-it-474.md)).
   No second list of who agreed is kept in Ordering.
2. **Ordering says when, and not what.** A periodic pass finds the customers
   with something newly running out and publishes an event with the customer's
   id and no product. The notice says that something is running out and links to
   the list, so neither a lock screen nor a mail provider learns what a person
   buys.
3. **Once for each estimate.** The pass records the purchase it reminded of, so
   a product is named again only after it is bought again, and several products
   in one pass are one reminder.
4. **Two switches, both needed.** A customer with the profile switched off has
   nothing to be reminded of, whatever their preference says.

## 5. The assistant's read

Also the second part. A read-only tool beside those `CustomerReadTools` holds
calls Ordering as the customer, under the authority their session already
carries, and answers the profile. That is another synchronous call of the
BFF's assistant, under [§9.7](../../backend-architecture/09-messaging.md)'s
rules and recorded as the assistant's call to Inventory is
([ADR-154](../../backend-architecture/adr/ADR-154-the-assistant-reads-whether-a-product-is-in-stock-through-an-inventory-grpc-hop-1452.md)).
The tool changes nothing: `propose_cart` proposes, and the customer
accepts
([ADR-351](../../backend-architecture/adr/ADR-351-the-assistant-proposes-a-cart-the-host-prices-it-and-only-the-customers-own-request-changes-one-2509.md)).

## 6. Delivery

| Part | Holds |
|---|---|
| 1 | The profile, its read, its switch, the cart's fill, the window and erasure |
| 2 | The reminder and the assistant's read |

## 7. Risks

- A profile can say more than a customer told anyone, as a product bought for an
  illness does. It is shown to them alone, and the reminder names no product.
- Whether a given country allows this without consent was not checked.
- An estimate from three purchases is often wrong. The contract calls it an
  estimate, and nothing is bought because of it.
