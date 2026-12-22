# A discount on the days a calendar names — design

Date: 2026-12-22. Status: proposed, for the owner to discuss; nothing here is
built, and section 11's questions are open until the owner answers them. Frozen
at write time; where this document and the blueprint disagree, the blueprint
wins, and the decisions it takes are recorded by the ADR its first part adds.

## 1. Intent

The owner asks for a discount on a basket that depends on when it is asked
for: on a day that is a holiday in Kazakhstan, the basket, its quote and the
order placed from it are cheaper by an amount set for that day, and staff can
change that amount while the platform runs. A client also needs to ask, on its
own, whether today carries such a discount, to show it before anything is in
the basket.

Three facts about the platform shape the answer:

- **A discount has one source.** What an order costs beside its goods comes
  from one port, `IPricingStep`, and one computation, `OrderPricer`, behind the
  cart's view, the quote and the order alike
  ([ADR-345](../../backend-architecture/adr/ADR-345-ordering-quotes-an-order-with-the-code-that-places-it-and-refuses-one-that-costs-more-than-its-quote-2493.md),
  [ADR-349](../../backend-architecture/adr/ADR-349-the-cart-is-a-module-inside-ordering-priced-as-the-order-is-and-named-by-its-version-2501.md)).
  A discount computed anywhere else is the disagreement between the cart's
  total and the order's that ADR-345 ended.
- **No code names a country**
  ([ADR-053](../../backend-architecture/adr/ADR-053-a-jurisdiction-is-a-value-the-deployment-is-given.md)
  rule 1). Kazakhstan's holidays are a deployment's data, not a type or a
  branch; the same code serves a deployment with another calendar, or none.
- **Kazakhstan's holidays cannot be computed.** Kurban Ait follows the lunar
  calendar and its date is fixed each year by the government, and the days off
  that a holiday on a weekend moves to are set by an annual decree. Calendar
  sites disagree on both for 2026. So the calendar is a list of dates someone
  publishes for each year, not a rule.

## 2. Goals and non-goals

**Goals.**

1. A calendar of dated entries, each a day with a name and a discount, kept in
   Ordering and changed by staff at run time, effective on the next price read
   by every replica.
2. The cart's view, the quote and the order grant the discount of the day the
   request is priced on, in the deployment's time zone, as one more discount
   off the goods, through the existing pricing step.
3. A public route that answers what today's discount is, if any, and until
   when it holds.
4. Kazakhstan's 2027 calendar shipped as reference data a deployment loads, not
   as code.

**Non-goals.**

- Discounts by time of day, by customer, by product or by category. The
  calendar grants one rate to the whole basket for a whole day.
- Computing holidays from rules, recurring entries, or fetching them from a
  third party at run time.
- A grace window that honours yesterday's discount for a basket quoted before
  midnight (section 7 says why, and section 11 asks).
- A back-office screen. Staff use the admin routes; a screen is a client's.

## 3. Where it lives

| Option | Verdict |
|---|---|
| **A rule in Ordering, wrapped around the pricing step** | Recommended. The cart, the quote and the order already ask one step; a decorator adds the day's discount to whatever that step answers, in both pricing modes |
| A promotions service behind the external protocol ([ADR-347](../../backend-architecture/adr/ADR-347-an-external-pricing-service-prices-an-order-over-a-neutral-protocol-before-its-transaction-opens-2493.md)) | Rejected. `External` mode replaces the built-in step whole, delivery charges included, so a deployment would need a service to say what delivery costs to get a holiday discount; and a calendar is a table, which fails [§3.3](../../backend-architecture/03-bounded-contexts.md)'s criteria for a service of its own |
| The BFF adds it to what Ordering answers | Rejected. The order would not carry it, so the customer would be charged more than they were shown |

ADR-347 says promotions are an adopter's own system and no table of options
stands in for one. That still holds for codes, loyalty and anything that turns
on who the customer is; a discount that turns only on the date is as narrow as
the built-in delivery charge, and the record this design's first part adds says
so as an amendment to ADR-347.

## 4. The calendar

### 4.1 The data

One table, `ordering.CalendarDays`, keyed by the date:

| Column | Holds |
|---|---|
| `Date` | The local date in the deployment's zone, the key |
| `Name` | What the day is, shown to a customer: `Nauryz` |
| `DiscountPercent` | From zero, exclusive, to `CalendarOptions.MaxPercent`, inclusive; a day listed with no discount is not listed |
| `Version` | Moves with every change, for the admin route's `If-Match` |
| `ChangedAt`, `ChangedBy` | When the row last changed and the staff subject who changed it |

Every change also appends a row to `ordering.CalendarDayChanges` — the date,
the old and new name and rate, when and by whom — because a price a customer
paid must be explainable after the row that granted it has moved.
`ChangedBy` is a staff member's subject identifier, which is personal data, so
the first part's pull request maps both tables in `docs/personal-data.md`.

The rate is a percentage and not an amount, because an amount needs one per
currency and a rule for a basket smaller than it; section 11 asks whether the
owner wants a fixed amount too. `CalendarOptions.MaxPercent`, 50 by default,
refuses a rate typed as 100 where 10 was meant.

A day is one entry, so Nauryz is three. A day off that a decree moves a
holiday to is an entry only where the deployment lists it; the reference data
lists the holidays themselves (section 11 asks).

### 4.2 Changing it

Behind a new staff permission, `orders:calendar`, in the realm as
[§11.4](../../backend-architecture/11-identity-authorization.md) adds one:

| Route | Does |
|---|---|
| `GET /v1/admin/calendar?from=&to=` | The entries between two dates, at most a year apart |
| `PUT /v1/admin/calendar/{date}` | Creates or replaces one day; `If-Match` on a replace, `412` on a stale version |
| `DELETE /v1/admin/calendar/{date}` | Removes one day; `If-Match` |
| `PUT /v1/admin/calendar/years/{year}` | Replaces a whole year in one transaction, for loading the reference data; every date must fall in that year |

A change to a past date is refused as `calendar.date_past`: an order already
placed keeps what it was granted
([ADR-339](../../backend-architecture/adr/ADR-339-an-order-has-charges-beside-its-lines-and-each-line-states-its-share-of-a-discount-2492.md)),
so editing history would only make the change log disagree with the orders.
Today may be changed, which is what "changed dynamically" asks.

### 4.3 What a change reaches

The calendar is read on every price, one lookup by primary key, with no cache,
so a change reaches every replica's next price read once it commits. A cart
priced a moment before and an order placed a moment after see different rates;
section 7 says what the customer sees then.

## 5. Granting the discount

### 5.1 The day a request is priced on

The day is the local date of the moment Ordering prices the request, read from
`TimeProvider`, in the zone `Ordering:Jurisdiction:TimeZone` names — a new
member of `OrderingJurisdictionOptions`, an IANA zone resolved at start as
Notifications' is, so a zone the image lacks refuses the host. Kazakhstan's
deployment names `Asia/Almaty`, one zone for the whole country since 1 March
2024.

The client never says what day it is. A date from the client would be a
discount anybody could ask for.

### 5.2 The step

`CalendarDiscountStep` decorates whichever `IPricingStep` the mode registers.
It asks the inner step first and passes on its refusals untouched. On an
answer, where today has an entry, it adds one discount off the goods:

- code `calendar`, an open code as ADR-339 spells one;
- amount: the rate times what is left of the goods after the inner step's
  discounts off lines and off the goods, rounded half to even to the
  currency's minor unit
  ([ADR-067](../../backend-architecture/adr/ADR-067-a-currencys-minor-unit-is-iso-4217s-held-once.md));
- off the goods, never a charge: delivery and a tip are not discounted.

ADR-339's allocation then spreads it across the lines, so a receipt and a
partial refund state each line's share as they already do. A discount that
rounds to nothing is not added.

A placed order is priced through `ReserveAsync`, not `QuoteAsync`
(`OrderPricer`), so the step overrides both: `ReserveAsync` asks the inner
step's `ReserveAsync`, so an external service still reserves what the order
consumes, and adds the day's discount to its answer exactly as `QuoteAsync`
does. `KeepAsync` and `GiveBackAsync` pass through: the calendar consumes
nothing, so an order holds nothing for it
([ADR-352](../../backend-architecture/adr/ADR-352-a-pricing-service-holds-what-an-order-consumes-until-the-order-is-confirmed-or-cancelled-2494.md)).

A refusal passed on is a refusal of the whole price. A cart whose step refuses
— a code the built-in step does not know, `order.delivery_unpriced`, or the
external step's `order.destination_needed` before a destination is given —
shows the goods alone with no charge and no discount, as
[E.6.17](../../backend-architecture/appendix-e-reference-domain.md#e617-the-cart)
has it, so no calendar discount either until the refusal is gone. The public
route in section 6 still names the day's discount meanwhile.

### 5.3 With other discounts

In `External` mode the service may grant its own discounts, and the calendar's
is taken off what they leave, so the two stack and the customer never pays
below zero. Section 11 asks whether the owner wants the larger of the two
instead.

## 6. Asking what today's discount is

`GET /v1/discounts/today`, anonymous, through the gateway under `anonymous`
with its per-address limiter:

```json
{
  "date": "2027-03-22",
  "name": "Nauryz",
  "discountPercent": 10,
  "validUntil": "2027-03-22T19:00:00Z"
}
```

`validUntil` is the next local midnight as an instant, so a client knows when
to ask again. With no entry for today the answer is `200` with `name` and
`discountPercent` null rather than `404`, since there being no discount is not
a missing resource. The response is cacheable to `validUntil` or 60 seconds,
whichever is sooner, so a change by staff shows within a minute. It reads the
same table through the same date computation as the step, so the banner and
the basket cannot name different days.

The cart's view, the quote and the order's breakdown need no new member, and
carry no discount code: the calendar discount is part of their `discount`
amounts, the total's and each line's share, as ADR-345 and E.6.17 already shape
them. The code `calendar` is kept on the order's lines with what each was
granted (ADR-339), for a receipt and a refund. A client wanting to say why the
total is lower, and the day's name, reads this route.

## 7. Midnight, and a rate that moves

A quote, a cart and an order are each priced when they are asked for, so a
basket quoted at 23:59 on a holiday and placed at 00:01 is placed without the
discount. Where the client sends the quoted figures, `QuotedTotal` and
`QuotedUpperBound`, that order costs more than its quote and ADR-345 refuses it
as `order.total_changed`, a `422` stating both figures; the client quotes again
and shows the new total. A client that sends neither has the order placed at
the higher price, which is why the first part's contract section tells clients
to send them. The same holds when staff lower today's rate between
the quote and the order. A raised rate, or a discount that starts at midnight,
makes the order cheaper than its quote, which ADR-345 places without asking.

No grace window is designed. Honouring a quote's discount after midnight needs
the quote to be a signed record the order can present, which the platform
deliberately does not keep (ADR-345: a quote has no effect).

## 8. Rolling it out

A replica without the step places an order without the discount a newer
replica showed, which ADR-345's refusal catches only where the client sent the
quoted figures, and which the customer sees as a price that jumped. So, as
ADR-339 and
[ADR-348](../../backend-architecture/adr/ADR-348-the-pricing-service-is-a-chart-value-the-rollout-holds-empty-until-both-tracks-ask-it-2493.md)
do, the step is off until `Ordering:Pricing:Calendar:From` holds a value: the
first date the calendar grants on, empty by default. The rollout holds that
chart value empty until both tracks run the release that carries it, which is
the emptiness
[ADR-126](../../backend-architecture/adr/ADR-126-the-rollout-keeps-a-values-path-empty-while-either-track-serves-a-revision-older-than-the-one-its-descriptor-names-1059.md)'s
hold reads; a boolean held `false` would read as a value and refuse every
rollout. Off, the step passes everything through, the public route answers no
discount and the admin routes still work, so the calendar can be loaded before
it is turned on.

## 9. Observability

- `ordering.pricing.calendar_discount` — a counter of discounts granted, by
  operation (cart, quote, order), no amount or customer on it.
- `ordering.calendar.horizon_days` — a gauge of the days until the last date
  the calendar lists. An alert fires below 30 while the step is on, so a year
  nobody loaded is noticed in December, not on 1 January. Its runbook says how
  to load a year.
- Each admin change is logged at `Information` with the date, the old and new
  rate and the actor, beside the change table.

## 10. Delivery

| Part | Holds |
|---|---|
| 1 | The ADR; the two tables and their migration; `CalendarOptions`; the time zone member; the admin routes, the permission in the realm and at the gateway (E.6.5), and a gateway route for `/v1/admin/calendar` under it; the public route and its gateway route; E.6's new contract section; the personal-data map |
| 2 | `CalendarDiscountStep`, the `From` key in the chart and the rollout's hold; the counter, the gauge, the alert and its runbook |
| 3 | `deploy/reference-data/calendar/kz-2027.json` with Kazakhstan's 2027 holidays as decreed, and the script that loads a file through the year route |

Tests that pin the risky parts: the local date at 18:59:59Z and 19:00:00Z
for `Asia/Almaty`, by `FakeTimeProvider`; the rounding and the allocation of a
calendar discount beside an external line discount; the quote-then-midnight
refusal end to end; a past-date change refused; the gauge's alert by a
promtool rule test.

## 11. Questions for the owner

Each has a recommended answer, which the parts above assume.

1. **Which days count.** The statutory holidays alone (recommended), or the
   moved days off a decree adds as well, such as 24 and 25 March 2026?
2. **A percentage, or an amount too.** A rate off the goods (recommended), or
   also a fixed amount per currency, with a rule for a basket smaller than it?
3. **Stacking.** The calendar's discount taken off what other discounts leave
   (recommended), or only the larger of the two?
4. **Which date.** The moment Ordering prices the request (recommended), or a
   delivery date once a delivery window exists?
5. **Midnight.** Refuse and re-quote as ADR-345 already does (recommended), or
   design a grace window and the signed quote it needs?
6. **Who may change it.** A new staff permission, `orders:calendar`
   (recommended), or `orders:admin`'s holders?
7. **The cap.** Is 50 per cent the right default for `MaxPercent`?

## 12. Risks

- Nobody loads next year's calendar. The gauge and its alert exist for that.
- A rate typed wrong is granted on every order that day. The cap bounds it and
  the change table says who typed it; nothing reverses discounts already
  granted.
- Every cart view now reads the calendar. It is one primary-key lookup, small
  beside the pricing step the view already calls.
- Calendar sites disagree about Kazakhstan's dates. The reference file is taken
  from the government's own decree for the year, never from an aggregator, and
  names the decree it was taken from.
