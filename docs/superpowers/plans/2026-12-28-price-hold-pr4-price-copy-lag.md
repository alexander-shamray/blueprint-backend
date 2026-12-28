# Price hold part 4: how late Ordering's prices are — implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or
> superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Ordering records how long a changed price took to reach `ordering.ProductPrices`, and an alert asks a person
to look when changes land minutes late.

**Architecture:** The price upsert says whether it changed a price. The projection records the age of the event once the
statement has committed, and only then. The alert counts late changes. It reads no percentile, because a shop may change
few prices in an hour.

**Tech Stack:** .NET 10, Dapper, OpenTelemetry metrics, Prometheus rules tested with promtool, the game-day scripts.

**Spec:** [`../specs/2026-12-28-price-hold-design.md`](../specs/2026-12-28-price-hold-design.md), section 9, third
item. It depends on no other part of the price hold.

## Global Constraints

- Class **C+D**: the projection and its tests, one new ADR with its Appendix A row, §13.3, §13.6, §13.7 and §13.9, and
  under D the alert, its cases, the runbook, the game-day scenario and the dashboard text.
- No metric carries an order, customer or product id. This one carries no tag of its own.
- The measurement is recorded after the write commits (ADR-018, ADR-166), never on an event that changed nothing.
- An alert has a runbook, a §13.6 row, a §13.9 row and a promtool case, and follows ADR-412.
- `docs/style-guide.md`: 120 columns, British spelling, comments of at most five lines. `.cs` files are CRLF, no BOM.

## Decisions this plan makes

1. **Only a changed amount is measured.** A sample is taken where an existing row's `Amount` moved. An insert is a
   first price, which `ProductPublished` brings. A redelivery changes no row. A republish (ADR-090) of an unchanged
   price moves `UpdatedAt` alone, and would otherwise report an age of days on a healthy table.
2. **A republish that repairs a wrong price is measured**, days late, because it was. The runbook says so.
3. **The instrument is Ordering's own**, not a sixth on `MessagingMetrics`: only this projection knows what changed, and
   the shared buckets end at 30 seconds.
4. **The threshold is 120 seconds and the alert is a ticket.** That is where `OutboxBrokerLaneStalled` pages, so
   anything slower than a self-healing retry counts. It fires on a second late change within 30 minutes (ADR-412).
5. **Clock skew is accepted.** The event's instant is Catalog's clock. A negative age is recorded as zero.

## Review Focus

- **A price that never arrives records nothing.** The runbook names the alerts that see it: `ErrorQueueDepth`,
  `QueueWithoutConsumer`, `OutboxBrokerLaneStalled`. Task 3.
- **The first late change after a restart** is the birth of a series, which `increase` does not see. Task 2.
- **A republish on a healthy table** must stay silent. Task 1.
- **The same price in lower case** (`eur`) must update and measure the one row. Task 1.
- **A write that fails and is retried** must be measured once, at the instant it landed. Task 1.

---

### Task 1: The measurement

**Files:**
- Create: `src/Services/Ordering/Ordering.Infrastructure/Projections/PriceCopyMetrics.cs`
- Modify: `ProductPriceProjection.cs` beside it (`UpsertSql`, `UpsertAsync`, `HandleAsync(PriceChanged)`),
  `Ordering.Infrastructure/DependencyInjection.cs`, `Ordering.Infrastructure/Observability/MetricsInitialiser.cs`
- Move: `tests/Common.Infrastructure.Tests/RecordedMeasurements.cs` to `tests/Common.TestSupport`, public, so that
  Ordering's suite can use it; its own tests stay where they are
- Test: `tests/Ordering.Api.Tests/ProductPriceProjectionTests.cs`, `MetricsRegistrationTests.cs`

**Interfaces, produced:**

```csharp
/// Meter "Ordering.PriceCopy"; histogram "pricing.copy.lag", unit "s",
/// bounds 1, 5, 10, 30, 60, 120, 300, 600, 1800, 3600.
public sealed class PriceCopyMetrics(IMeterFactory meters)
{
    public void Changed(TimeSpan age);   // below zero is recorded as zero
}
```

- [ ] **Step 1: Write the failing tests**, over the real engine with a `FakeTimeProvider` and `RecordedMeasurements`,
  as `IntegrationEventConsumerTests` uses them:

  | Test | Given | Recorded |
  |---|---|---|
  | `A_changed_price_records_how_late_it_landed` | Row at 10.00; `PriceChanged` to 12.00 raised 90 s ago | one sample, 90 |
  | `The_same_event_again_records_nothing` | The same event twice | one sample |
  | `A_stale_change_records_nothing` | Row newer than the event | none |
  | `A_first_price_records_nothing` | No row; `PriceChanged` | none |
  | `A_republished_price_that_did_not_move_records_nothing` | Row at 12.00; a later event at 12.00 | none, and `UpdatedAt` moved |
  | `A_publication_records_nothing` | Row at 10.00; `ProductPublished` at 12.00 | none |
  | `A_currency_in_lower_case_is_the_same_row` | Row `EUR`; event `eur` | one sample, one row |
  | `A_write_that_fails_records_nothing` | The connection fails | none, and the exception leaves the handler |
  | `A_clock_ahead_of_ours_records_zero` | Event raised 3 s in the future | one sample, 0 |

- [ ] **Step 2: Run them and see them fail**

  Run:
  `dotnet test tests/Ordering.Api.Tests/Ordering.Api.Tests.csproj --filter "FullyQualifiedName~ProductPriceProjectionTests"`
  Expected: the build fails on `PriceCopyMetrics`.

- [ ] **Step 3: Implement**

  `UpsertSql`'s `MERGE` reports whether a matched row's amount changed, by `OUTPUT` into a table variable, read after
  `COMMIT`; the guard and the lock order stay as they are. `UpsertAsync` returns `Task<bool>`. Only the `PriceChanged`
  handler records, with `TimeProvider.GetUtcNow() - OccurredAt`. Register the type as `PricingMetrics` is, and add it to
  `MetricsInitialiser` and to `OwnMetrics` in `MetricsRegistrationTests`.

- [ ] **Step 4: Run the class, `MetricsRegistrationTests` and `CatalogEventEndpointTests`.** Expected: pass.

- [ ] **Step 5: Commit** — `feat(ordering): a changed price records how late it reached Ordering's copy`

### Task 2: The alert

**Files:**
- Modify: `deploy/observability/alerts/platform-alerts.yaml`, `platform-alerts.test.yaml` beside it

- [ ] **Step 1: Write the failing cases**: silent with no samples; silent on one change at 200 s; silent on twenty at
  30 s; fires on two at 200 s ten minutes apart; fires where a series is born holding two late changes; clears once the
  window has passed.
- [ ] **Step 2: Run promtool as the `rules` job of `.github/workflows/observability.yml` does.** Expected: the two
  firing cases fail.
- [ ] **Step 3: Add `PriceCopyLate`**, `severity: ticket`, `owner: service`: changes counted above the `le` bound of 120
  over 30 minutes, more than 1.5, with `LinesTaxedByDefault`'s branch for a series born in the window. Match `le` as
  `DeliveryLagHigh` does, `120(\\.0)?`. Its runbook is `docs/runbooks/price-copy-late.md`.
- [ ] **Step 4: Run promtool again.** Expected: pass. Commit with Task 3, since `check.py` refuses an alert without a
  runbook.

### Task 3: The runbook, the chapter and the ADR

**Files:**
- Create: `docs/runbooks/price-copy-late.md`, `tools/game-day/scenarios/price_copy_late.py`, the ADR (`new-adr`)
- Modify: `docs/backend-architecture/13-observability.md` (§13.3's metric table, §13.6, §13.7, §13.9), Appendix E's
  table of domain alerts, `docs/runbooks/README.md`, `docs/runbooks/projection-lag.md`

- [ ] **Step 1: Write the runbook** in the form `docs/runbooks/README.md` gives. It says what the lag means for a buyer
  (an order priced at the old amount, and a price hold that compares against it), where to look (Catalog's outbox, the
  `catalog-events` queue, Ordering's consume errors), what a republish looks like, and which alerts see a price that
  never arrived.
- [ ] **Step 2: Write the scenario.** It pauses Ordering's consumer rather than stopping it, as `queue_backlog.py` does
  and says why, changes two prices, waits past the threshold, resumes, and asserts the alert.
- [ ] **Step 3: Amend §13.7.** The gap it names is closed for `ordering.ProductPrices` and stays open for the other
  broker-fed read models. Amend the passages that repeat it: the local lane's description in `platform-alerts.yaml`,
  `projection-lag.md`'s coverage section and Appendix E's. Add no SLO row: a ticket on late changes is not a target.
- [ ] **Step 4: Write the ADR** with decisions 1 to 5 and the shared-instrument alternative rejected.
- [ ] **Step 5: Run the gates**, side by side: `py -3.12 deploy/observability/check.py`;
  `py -3.12 -m unittest discover -s deploy/observability -p "test_*.py"`;
  `py -3.12 -m unittest discover -s tools/game-day`; promtool. Expected: pass.
- [ ] **Step 6: Commit** — `feat(observability): a ticket says when changed prices reach Ordering minutes late`
- [ ] **Step 7: Run what `docs/harness-local.md` *Ship checks* names for class C, and the Ordering suites whole.**
