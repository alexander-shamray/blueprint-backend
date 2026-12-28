# Price hold part 2a: the contracts and `Web.Bff` — implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or
> superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The buyer's order shows until when its price is held, a price waiting for their answer, and the new totals and
payment link once a price has changed.

**Architecture:** Consumers ship first (ADR-026). `Web.Bff` learns Ordering's new events while nothing publishes them,
and its projection gives the same row in whatever order they come. Payments marks a refund that returns an ended
attempt's money, so the BFF does not count it against the order.

**Tech Stack:** .NET 10, EF Core migrations, Dapper, MassTransit on RabbitMQ, xUnit, Shouldly.

**Spec:** [`../specs/2026-12-28-price-hold-design.md`](../specs/2026-12-28-price-hold-design.md), section 7. **Read
[`2026-12-28-price-hold-series.md`](2026-12-28-price-hold-series.md) first**: it owns the contracts' names and members.

## Global Constraints

- Class **C+D**, as #2737 and #3188 were. One new ADR with its Appendix A row. `docs/personal-data.md` changes only if a
  column holds something about a person, and none here does.
- Every contract change is additive; no contract carries a payment action's value or a sequence below zero.
- Nothing publishes the new Ordering events yet: each has a line `Ordering publishes <Name> #3193` in
  `.github/messaging-gate/owed.txt`.
- An order that was never re-priced reads as it does today, member for member.
- 120 columns, British spelling, comments of at most five lines; `.cs` files are CRLF, no BOM.

## Review Focus

- **`OrderRepriced` before `OrderPlaced`.** Its lines carry no quantity, so they cannot be written until the order's do.
  Task 3.
- **An amendment after the re-pricing.** Its total and lines must win whichever comes first. Task 3.
- **The dead payment link.** The first attempt's link must go when the order is re-priced, and must not come back with a
  late message. Task 4.
- **Late money returned for the ended first attempt**, the commonest case, must be marked although its sequence is zero.
  Task 2.
- **An erased buyer.** A write that names no customer must not bring back a row of an erased one. Task 3.

---

### Task 1: The contracts

**Files:**
- Modify: `src/BuildingBlocks/Common.Contracts/Ordering/V2/OrderPlaced.cs`, `OrderRepriced.cs`;
  `Ordering/V1/Commands.cs` (`CancelReasons`); `Payments/V1/PaymentEvents.cs`
- Create: `Ordering/V2/OrderPriceHoldExtended.cs`, `OrderPriceProposed.cs`, `OrderPriceProposalClosed.cs`
- Test: `tests/Platform.IntegrationTests/Contracts/Ordering/OrderingContracts.cs`,
  `Contracts/Payments/PaymentsContracts.cs` and both `contract-shapes.json`

**Interfaces, produced:** the rows of the series' *Contracts* table, all but `OrderPricesMoved`.

- [ ] **Step 1: Add the samples and the optional members to the contract suites and run them.** Run:
  `dotnet test tests/Platform.IntegrationTests/Platform.IntegrationTests.csproj --filter "FullyQualifiedName~Contracts"`.
  Expected: the build fails on `OrderPriceProposed`.
- [ ] **Step 2: Write the contracts**, in the form of `OrderAmendmentProposed` and `OrderAmendmentClosed`.
- [ ] **Step 3: Regenerate the shapes and run again.** Expected: pass, and the shapes' diff only adds.
- [ ] **Step 4: Commit** — `feat(contracts): Ordering can say how long a price is held and put a new one to its buyer`

### Task 2: A refund says it is an ended attempt's

**Files:**
- Modify: `Payments.Domain/Refunds/Refund.cs` and its events,
  `Payments.Application/Integration/PaymentsIntegrationEventMapper.cs`
- Test: `tests/Payments.Domain.Tests/PaymentAttemptTests.cs`,
  `tests/Payments.Application.Tests/PaymentsIntegrationEventMapperTests.cs`, `RecordLateReturnHandlerTests.cs`

**Interfaces, produced:** `PaymentRefundedDomainEvent` and `PaymentRefundFailedDomainEvent` gain `int? EndedAttempt`.

- [ ] **Step 1: Write the failing tests.** The refund of late money of ended attempt 1 publishes `EndedAttempt` 1 and of
  attempt 2 publishes 2, succeeded and failed alike. A refund an operator asked for on attempt 2, a cancelled order's
  return and a supplement's refund publish none.
- [ ] **Step 2: Run both suites and see them fail** on `EndedAttempt`.
- [ ] **Step 3: Implement.** The mark comes from the refund's reason, `DeclineReasons.Repriced`, and its number from
  `PaymentIntentId.Attempt`; the sequence alone cannot tell, since attempt 1's is zero.
- [ ] **Step 4: Run them and see them pass. Commit** — `feat(payments): the return of an ended attempt's money says so`

### Task 3: The projection of the price

**Files:**
- Modify: `src/BFF/Web.Bff/Orders/OrderProjection.cs`, `OrderReader.cs`, `OrderReadRows.cs`;
  `src/BFF/Web.Bff.Persistence/OrderRow.cs`, `BffDbContext.cs`, its configurations;
  `Web.Bff/Messaging/DependencyInjection.cs`
- Create: `Web.Bff.Persistence/OrderPriceProposalRow.cs`; the migration `AddOrderPriceHold`
- Modify: `tools/bff-replay/ReplayedEvents.cs`, `ProjectionReset.cs`; `deploy/compose/rabbitmq/definitions.json`
- Test: `tests/Web.Bff.Tests/OrderProjectionTests.cs`, `OrderEvents.cs`, `ErasedSubjectProjectionTests.cs`,
  `MessagingRegistrationTests.cs`, `BffOrderEventsTests.cs`, `ReplayTests.cs`

**Interfaces, produced:** columns on `bff.Orders`: `PriceHeldUntil`, `PricedAttempt int NOT NULL DEFAULT 1`,
`RepricedLines` (JSON, null). Table `bff.OrderPriceProposals`, keyed `(OrderId, ProposalId)`, deleted with its order,
with `ClosedAt` and `Outcome` null until it closes.

- [ ] **Step 1: Write the failing tests**, on the real engine:
  - The four events join `Pairs` and `Every_pair_commutes`, with `OrderPlaced`, `OrderAmended`, `OrderCancelled` and
    `PaymentActionRequired`.
  - `A_repricing_replaces_the_totals_the_breakdown_and_the_line_prices`; charge lines and `PricesIncludeTax` stay.
  - `A_repricing_before_its_placement_is_applied_when_the_lines_arrive`.
  - `An_amendment_wins_over_a_repricing_whichever_comes_first`; `Revision` is not touched by a re-pricing.
  - `A_lower_attempt_changes_nothing`; `The_later_deadline_stands`.
  - `A_refund_of_an_ended_attempt_is_not_the_orders`: `RefundedAmount` and `RefundedAt` stay as they were.
  - `A_repricing_of_an_erased_buyers_order_leaves_no_row`.
- [ ] **Step 2: Run and see them fail**:
  `dotnet test tests/Web.Bff.Tests/Web.Bff.Tests.csproj --filter "FullyQualifiedName~OrderProjectionTests"`.
- [ ] **Step 3: Implement.** A re-pricing writes only where its attempt is higher than `PricedAttempt` and no revision
  is set. `PlacedSql` keeps the total and the authorisation amount of a row already re-priced, and applies
  `RepricedLines` to the lines it inserts. Each write that names no customer ends with `DeleteOwnerlessErasedSql`, and
  moves `AsOf`, or the event stream says nothing. All four events go on `bff-amendment-events`: no release publishes
  them, so no old replica can skip one (ADR-283).
- [ ] **Step 4: Run the class, `ReplayTests`, `MessagingRegistrationTests`, `BffOrderEventsTests`, `DatabaseSmokeTests`,
  and `py -3.12 -m unittest discover -s deploy/compose/rabbitmq`.** Expected: pass.
- [ ] **Step 5: Commit** — `feat(bff): the BFF keeps an order's held price and the price put to its buyer`

### Task 4: What the buyer reads

**Files:**
- Modify: `src/BFF/Web.Bff/Orders/OrderResponses.cs`, `OrderView.cs`, `OrderProjection.cs` (`ActionRequiredSql`),
  `CancellationOutcome.cs`; `Web.Bff.Persistence/OrderRow.cs` (`PaymentActionAttempt`)
- Test: `OrderViewTests.cs`, `OrderEndpointTests.cs`, `OrderProjectionTests.cs`, `CancellationOutcomeTests.cs`

**Interfaces, produced:**

```csharp
// OrderDetail gains, both null for an order without them:
DateTimeOffset? PriceHeldUntil;      // null once authorised, cancelled or closed
PriceProposalFacts? PriceProposal;   // the open one, apart from the amendment's Proposal
public sealed record PriceProposalFacts(
    Guid ProposalId, Money HeldTotal, Money Total, Money HeldAuthorisation, Money Authorisation,
    DateTimeOffset ExpiresAt, IReadOnlyList<ProposedPriceFacts> Lines);
public sealed record ProposedPriceFacts(Guid LineId, Guid ProductId, Money HeldUnitPrice, Money UnitPrice);
```

  Take `Money`'s spelling from the records beside them.

- [ ] **Step 1: Write the failing tests.** The detail and the event stream show an open proposal and drop a closed one.
  A `PaymentActionRequired` for attempt 2 replaces attempt 1's action; attempt 1's, arriving late, changes nothing; a
  re-pricing clears an action of an older attempt. `price_declined` and `price_unanswered` read as `cancelled`, never as
  `declined`, which would say the card was refused.
- [ ] **Step 2: Run and see them fail. Step 3: Implement. Step 4: Run the whole `Web.Bff.Tests`.** Expected: pass.
- [ ] **Step 5: Commit** — `feat(bff): a buyer sees the price they are asked about and the payment that is live`

### Task 5: The ADR and the chapter

- [ ] **Step 1: Write the ADR** (`new-adr`): what the BFF shows of a hold, the rank of a re-pricing below an amendment,
  and `EndedAttempt`. It amends ADR-413, whose *Consequences* says a refund names no attempt. That paragraph also says
  Receipts misreads it; Receipts counts only refunds whose reference matches a capture, so check that and say so.
- [ ] **Step 2: Amend Appendix E**: E.1.1 and E.5.1 (Ordering publishes, owed; `Web.Bff` consumes), E.6.10's response
  and cancellation table. Write the owed lines.
- [ ] **Step 3: Run what `docs/harness-local.md` *Ship checks* names for class C**, and side by side with `--no-build`:
  `Web.Bff.Tests`, the three Payments suites, `Platform.IntegrationTests`, and `Platform.slnx` with
  `--filter "Category!=Integration"`. Expected: pass.
- [ ] **Step 4: Commit** — `docs(bff): what a buyer is shown of a held price`
