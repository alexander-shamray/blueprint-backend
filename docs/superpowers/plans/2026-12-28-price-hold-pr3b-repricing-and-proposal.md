# Price hold part 3b: compare, re-price, ask — implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or
> superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** An unpaid order can compare its held prices with the current ones, extend its hold, take lower prices, or put
higher ones to its customer, who agrees or refuses.

**Architecture:** The decisions live in `Order`; three commands and two routes reach them. The saga that sends the
commands is parts 3c and 3d, so with this merged alone nothing opens a proposal.

**Tech Stack:** .NET 10, EF Core, Dapper, ASP.NET Core minimal endpoints, xUnit, Shouldly.

**Spec:** [`../specs/2026-12-28-price-hold-design.md`](../specs/2026-12-28-price-hold-design.md), sections 6 and 7.
**Read [`2026-12-28-price-hold-series.md`](2026-12-28-price-hold-series.md) first**: it owns the commands, the events,
the times and decisions 1, 2 and 5.

## Global Constraints

- Class **C+D**; parts 2a, 2b and 3a are merged. One ADR.
- Only unit prices are re-priced. Quantities, tax rates, charges and discounts keep what the order was placed with,
  and tax is computed again. A discount is cut to the line's new amount, and the original grant is kept, so a price
  that rises again finds it whole.
- A re-pricing never moves `Revision`, which is an amendment's.
- An order without a deadline is refused by every new command as a no-op, and its answer routes are 404.
- Only the order's own customer answers; anyone else, `orders:admin` included, gets 404.
- 120 columns, British spelling, comments of at most five lines; `.cs` files are CRLF, no BOM.

## Review Focus

- **A product sold by weight**: the total may fall while the amount held rises, which is a question. Task 1.
- **A price of zero with a discount** divides by zero in `ProRata.Of` as `DiscountOn` stands. Task 1.
- **The customer agrees as the proposal expires**: one outcome. Task 3.
- **The customer cancels with a proposal open**: it closes as `cancelled`, and a later answer is refused. Task 2.
- **A late `OrderPlaced` in the summary projection** must not write the placed total over the new one. Task 4.

---

### Task 1: Pricing an order again

**Files:**
- Modify: `src/Services/Ordering/Ordering.Domain/Orders/Order.cs`, `OrderLine.cs`, `OrderBreakdown.cs`
- Create: `Ordering.Domain/Orders/CurrentPrice.cs`, `PriceComparison.cs`
- Test: `tests/Ordering.Domain.Tests/OrderRepricingTests.cs`

**Interfaces, produced:**

```csharp
public sealed record CurrentPrice(decimal UnitPrice, string Unit);
/// What the order would come to at these prices, computed without changing it.
public sealed record PriceComparison(
    IReadOnlyList<(OrderLineId Line, decimal Held, decimal Current)> Changed,
    Money Total, Money AuthorisationAmount, bool Rises);
// Order
public PriceComparison Compare(IReadOnlyDictionary<ProductId, CurrentPrice> prices, bool pricesIncludeTax);
```

- [ ] **Step 1: Write the failing tests.**

  | Given | Then |
  |---|---|
  | Nothing changed | `Changed` empty, `Rises` false, both amounts the order's |
  | One line 100 to 108, a charge, tax | One changed line; the total by the breakdown's own arithmetic; `Rises` true |
  | One up, one down, both amounts lower | `Rises` false |
  | By weight, total lower and upper bound higher | `Rises` true |
  | Only one of the two amounts higher, either way round | `Rises` true |
  | No current price; another unit; the other tax rule | The line keeps its price and is not changed |
  | A fixed discount of 50 on a line that falls to 30 | The discount is 30, the line comes to zero |
  | The same line rises to 80 after that | The discount is 50 |
  | A price of zero with a discount | No exception, a zero line |

- [ ] **Step 2: See them fail, then implement.** `OrderBreakdown.Of` prices the hypothetical order; extract the
  authorisation amount's computation from `Order.Place` so that both use one. `min(granted, amount)` is taken when read.
- [ ] **Step 3: Run `Ordering.Domain.Tests` whole. Commit** —
  `feat(ordering): an unpaid order can be priced again without being changed`

### Task 2: The decisions

**Files:**
- Modify: `Order.cs`, `Order.Cancel`, `CancellationReason.cs`, `Ordering.Application/Orders/CancellationReasons.cs`
- Create: `Ordering.Domain/Orders/PriceProposal.cs` and its events; `PriceProposalId` or the existing `ProposalId`
- Test: `tests/Ordering.Domain.Tests/OrderPriceHoldTests.cs`

**Interfaces, produced:**

```csharp
// Order; each returns without effect unless AwaitingPayment with a hold, on the attempt named
public void CheckHeldPrices(int attempt, PriceComparison comparison, DateTimeOffset now);
public void Reprice(int attempt, PriceComparison comparison, TimeSpan consentTimeout, decimal ceiling,
    DateTimeOffset now);
public void ExpirePriceWait(int attempt, DateTimeOffset now);
public void AcceptPrice(ProposalId proposal, DateTimeOffset now);
public void DeclinePrice(ProposalId proposal, DateTimeOffset now);
```

  Domain events, one for each contract: hold extended, prices moved, price proposed, price proposal closed, repriced.

- [ ] **Step 1: Write the failing tests**, one for each row of the series' three tables, and:
  - `Reprice` names the attempt after `PaymentAttempt`; any other number changes nothing. The attempt is raised when the
    new prices are applied, by a lower price or an acceptance.
  - `Reprice` where the prices went back to the held ones raises *repriced* with the same amounts: the old attempt has
    ended, so a new one is needed.
  - A new total at the ceiling or above cancels as `price_declined`, with no proposal.
  - An acceptance applies the proposal's own prices, whatever is current by then, and sets the deadline by `NewWindow`.
  - The same answer again succeeds and raises nothing. The other answer, or one after `ExpiresAt`, throws
    `DomainException`, as the amendment's does; Task 3's handler returns `OrderErrors.ProposalClosed`.
  - `Cancel` with a proposal open closes it as `cancelled`. `ConfirmPayment` with one open is a defect and throws.
  - *Repriced* carries `PreviousTotalAmount`, and `ProposalId` only after an acceptance.
- [ ] **Step 2: See them fail, implement, see them pass.** `_authorisationAmount` moves with the prices, since
  `ConfirmPayment` falls back to it. `PendingProposal` stays the amendment's: keep the two collections apart.
- [ ] **Step 3: Commit** — `feat(ordering): an order asks its customer about a price that rose and takes one that fell`

### Task 3: The handlers and the routes

**Files:**
- Create: under `Ordering.Application/Orders/`: `CheckHeldPrices/`, `RepriceOrder/`, `ExpirePriceWait/`,
  `AnswerPriceProposal/`; `Ordering.Infrastructure/Persistence/PriceProposalConfiguration.cs`; the migration
  `AddOrderPriceProposals`
- Modify: `Ordering.Api/Endpoints/OrderEndpoints.cs`, `OrderRepository.cs`,
  `Integration/OrderingIntegrationEventMapper.cs`, `Messaging/CommandMappers.cs`, Ordering's internal command
  contracts, `src/BuildingBlocks/Common.Contracts/Ordering/V2/OrderPricesMoved.cs`
- Test: `tests/Ordering.Application.Tests/PriceProposalHandlerTests.cs`, `OrderingIntegrationEventMapperTests.cs`,
  `OutboxSerialisationTests.cs`; `tests/Ordering.Api.Tests/PriceProposalTests.cs`, `WriteEndpointRuleTests.cs`,
  `MessagingRegistrationTests.cs`, `DatabaseSmokeTests.cs`; the contract suites

**Interfaces, produced:** the series' three commands on `ordering-commands`;
`POST /v1/orders/{id}/price-proposals/{proposalId}/accept` and `/decline`, 204, behind `orders:write`,
`RetrySafety.Convergent`, named `AcceptPriceProposal` and `DeclinePriceProposal`.

- [ ] **Step 1: Write the failing tests** in `OrderProposalTests`' form: the owner accepts and declines; a repeat is
  204; a closed or expired proposal is 422 with `ProposalClosed`; another customer and an admin are 404; an unknown
  proposal is 404; two answers at once leave one outcome. Over the real engine and broker: `CheckHeldPrices` for a
  price unchanged and one changed, `RepriceOrder` for one lower and one higher, `ExpirePriceWait` before and after an
  answer, and each command twice.
- [ ] **Step 2: See them fail, then implement.** Prices come through `IProductPriceReader.GetAsync` in the order's
  currency; a product it leaves out has no current price. The external pricing service is not called: its reservation
  ends only by a commit or a release. The table is `ordering.OrderPriceProposals`, keyed `(OrderId, Id)`, `State` a
  concurrency token, lines as JSON. It names nobody, so an erasure leaves it (ADR-335's argument).
- [ ] **Step 3: Publish.** The mapper sends all five events. Delete the lines of `.github/messaging-gate/owed.txt` that
  they settle; `OrderPricesMoved`'s consumer is owed to #3195 and `OrderRepriced`'s by the saga to #3196, where
  the gate asks for one.
- [ ] **Step 4: Run the three Ordering suites, the contract suites and the messaging gate. Commit** —
  `feat(ordering): a customer answers a new price on their order`

### Task 4: The staff list, the ADR and the chapter

- [ ] **Step 1: The summary's total.** `OrderSummaryProjection` handles *repriced* with a rank column,
  `PricedAttempt`, as the BFF does: a re-pricing writes over a placement and never over an amendment, in any order of
  arrival. Test each pair.
- [ ] **Step 2: Judge `RecordCapture` and `PaymentCapturedHandler`**: only the live attempt is captured, and its
  `Sequence` is absent (ADR-413). Add the test that an order captured after a re-pricing records the capture once.
- [ ] **Step 3: Write the ADR** (amends ADR-335 and ADR-345; records the series' decisions 1, 2 and 5). Amend Appendix
  E's E.1.1, E.5.1, E.6.2, E.9.4 and E.9.5, and the chapter passages on proposals and cancellation reasons.
- [ ] **Step 4: Run what `docs/harness-local.md` *Ship checks* names for class C, the Ordering suites, `Web.Bff.Tests`,
  `Notifications.Worker.Tests` and `Platform.IntegrationTests`.** Expected: pass.
- [ ] **Step 5: Commit** — `docs(ordering): how an unpaid order's price is compared, changed and agreed`
