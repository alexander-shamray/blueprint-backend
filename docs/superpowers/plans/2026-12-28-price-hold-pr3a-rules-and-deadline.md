# Price hold part 3a: the rules and the deadline — implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or
> superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** An operator can say, in a file read while Ordering runs, how long a price is held; each order placed with the
switch on stores its own deadline and publishes it.

**Architecture:** `Ordering:PriceHold` is read from a mounted file that reloads. A holder keeps the last rules that were
valid, so a broken file changes nothing. The domain computes the window; placement stores it. Nothing acts on it until
part 3c.

**Tech Stack:** .NET 10 configuration, EF Core, Helm, xUnit, Shouldly.

**Spec:** [`../specs/2026-12-28-price-hold-design.md`](../specs/2026-12-28-price-hold-design.md), section 5. **Read
[`2026-12-28-price-hold-series.md`](2026-12-28-price-hold-series.md) first.**

## Global Constraints

- Class **C+D**: Ordering, the shared switch file where it must grow, one ADR and its section, and under D the chart.
- Defaults: `Enabled` false, `DefaultWindow` 15 minutes, `Rules` empty, `ConsentTimeout` 10 minutes, `OverallLimit` 60
  minutes. The minimum window is 10 minutes and is a constant, not a key.
- Bounds: every window at least the minimum window; the minimum window above the bound value of `StockTimeoutDelay`;
  `ConsentTimeout` at least 1 minute; `OverallLimit` at least the longest window + `ConsentTimeout` + the minimum
  window.
- The host refuses to start on rules outside the bounds. A reload outside them, or a file that does not parse, keeps the
  rules last read and is logged.
- `Microsoft.Extensions.Options` stays out of Application (§4.2).
- 120 columns, British spelling, comments of at most five lines; `.cs` files are CRLF, no BOM.

## Review Focus

- **A reload outside the bounds** must not fail a checkout. ADR-402 covers only a file that does not parse. Task 2.
- **Rules in two sources merge by index**, so a rule list in the environment and in the file would mix. Task 2.
- **A price exactly on a boundary** belongs to one rule: `From` is included and `Below` is not. Task 1.
- **An operator lengthens `StockTimeoutDelay`** past ten minutes: the host says so at start. Task 2.
- **A Kubernetes file change arrives as a symlink swap** that a plain watcher misses. Task 4.

---

### Task 1: The rules, in the domain

**Files:**
- Create: `src/Services/Ordering/Ordering.Domain/Orders/PriceHoldRules.cs`, `PriceHoldTimes.cs`
- Test: `tests/Ordering.Domain.Tests/PriceHoldRulesTests.cs`, `PriceHoldTimesTests.cs`

**Interfaces, produced:**

```csharp
public enum PriceMeasure { UnitPrice, OrderTotal }
public sealed record PriceHoldRule(string Currency, PriceMeasure Measure, decimal? From, decimal? Below,
    TimeSpan Window);
public sealed record PriceHoldRules(
    bool Enabled, TimeSpan DefaultWindow, IReadOnlyList<PriceHoldRule> Rules, TimeSpan ConsentTimeout,
    TimeSpan OverallLimit)
{
    public static readonly TimeSpan MinimumWindow = TimeSpan.FromMinutes(10);
    public static PriceHoldRules Off { get; }
    public TimeSpan WindowFor(string currency, IEnumerable<decimal> unitPrices, decimal total);
}
/// The series' table "The time that is left". Null: too little is left.
public static class PriceHoldTimes
{
    public static DateTimeOffset? Extension(DateTimeOffset now, TimeSpan window, DateTimeOffset limit);
    public static DateTimeOffset? Proposal(DateTimeOffset now, TimeSpan consent, DateTimeOffset limit);
    public static DateTimeOffset? NewWindow(DateTimeOffset now, TimeSpan window, DateTimeOffset limit);
}
```

- [ ] **Step 1: Write the failing tests**, with the design's example rules (unit price from 50 000: 10 minutes; below
  1 000: 30 minutes; total from 100 000: 10 minutes; default 15):

  | Unit prices | Total | Window |
  |---|---|---|
  | 5 000 | 5 000 | 15 |
  | 500 | 500 | 30 |
  | 500, 5 000 | 5 500 | 15 |
  | 500, 50 000 | 50 500 | 10 |
  | 999.99 | 999.99 | 30 |
  | 1 000 | 1 000 | 15 |
  | 500, two hundred lines | 100 000 | 10 |
  | 500 in another currency | 500 | 15 |

  Two rules match one line: the shorter. For the times: one case each side of every bound in the series' table.
- [ ] **Step 2: See them fail, implement, see them pass.**
  Run: `dotnet test tests/Ordering.Domain.Tests/Ordering.Domain.Tests.csproj`.
- [ ] **Step 3: Commit** — `feat(ordering): how long a price is held follows rules on the price`

### Task 2: The file and the holder

**Files:**
- Create: `Ordering.Infrastructure/PriceHold/PriceHoldOptions.cs`, `PriceHoldOptionsValidator.cs`, `PriceHoldFile.cs`,
  `ReloadingPriceHoldRules.cs`; `Ordering.Application/Orders/IPriceHoldRules.cs`
- Modify: `Ordering.Infrastructure/DependencyInjection.cs`, Ordering's composition root
- Test: `tests/Ordering.Application.Tests/PriceHoldOptionsTests.cs` beside `PricingOptionsTests`,
  `tests/Ordering.Api.Tests/PriceHoldFileTests.cs`, `RetentionMapTests.cs`

**Interfaces, produced:** `public interface IPriceHoldRules { PriceHoldRules Current { get; } }`, a singleton. Key
`Ordering:PriceHold:File` names the path; with none, or no file there, the defaults hold.

- [ ] **Step 1: Write the failing tests.** Start: each bound broken stops the host and names its key; the defaults
  start; `StockTimeoutDelay` at 11 minutes stops it. Reload: a valid file is seen by the next read; a file out of
  bounds, one that does not parse and one deleted each keep the last rules and log once; a valid one after that is
  taken. A `Rules` entry in any other source stops the host.
- [ ] **Step 2: See them fail, then implement.** The source is `SwitchFile.AddSwitchFile`, wrapped as
  `RouteSwitchFile` wraps it, admitting `Ordering:PriceHold:*` alone. The validator follows `PricingOptionsValidator`.
  The holder validates on each change and swaps one reference; a read never throws. `Enabled` is one of the reloaded
  keys.
- [ ] **Step 3: Run both suites. Commit** — `feat(ordering): an operator changes the price rules without a restart`

### Task 3: The order's deadline

**Files:**
- Modify: `Ordering.Domain/Orders/Order.cs` (`Place`), `Events/OrderPlacedDomainEvent`,
  `Ordering.Application/Orders/PlaceOrder/PlaceOrderHandler.cs` and `Pricing/PricedOrder.cs`,
  `Integration/OrderingIntegrationEventMapper.cs`, the `Order` configuration
- Create: the migration `AddOrderPriceHold`
- Test: `OrderTests`, `OrderPricingTests.cs`, `OrderingIntegrationEventMapperTests.cs`, `OutboxSerialisationTests.cs`,
  `DatabaseSmokeTests.cs`, and one test through the endpoint

**Interfaces, produced:** `Order.PriceHeldUntil`, `PriceWindow`, `PriceLimit`, all null without a hold;
`Order.PaymentAttempt`, 1. `Order.Place` gains `PriceHoldRules? hold = null`.

- [ ] **Step 1: Write the failing tests.** Off: all three are null and `OrderPlaced` carries neither. On: `now` plus
  the window, and the limit at `now` plus `OverallLimit`; `OrderPlaced` carries both, equal to the stored ones. The
  rules change between two placements: the first order keeps its own. A refused `QuotedTotal` stores nothing.
- [ ] **Step 2: See them fail, then implement.** The window is judged on each line's `UnitPrice` and the order's
  `Total`, after the `QuotedTotal` check. Columns are nullable, or defaulted for the attempt, so a pod of the release
  before still inserts.
- [ ] **Step 3: Run the three Ordering suites. Commit** — `feat(ordering): an order says until when its prices are held`

### Task 4: The chart, the ADR and the chapter

- [ ] **Step 1: Mount the file**: a ConfigMap in Ordering's chart on `route-switch.yaml`'s model, a directory mount
  and never a `subPath`, left out of the pod's checksum. Ordering is not `suspendable`, so `_configmap.tpl`'s polling
  watcher must be widened to it. Add the cases to `deploy/helm/smoke.sh` beside the route switch's: off by default,
  rendered rules, no restart on a change.
- [ ] **Step 2: Decide what a canary reads** by ADR-126 and record it: rules read by both versions must be readable by
  the older.
- [ ] **Step 3: Write the ADR**: the hold, its rules, what is stored on the order, and a semantic check on reload. It
  amends ADR-113, ADR-187 and ADR-402. Amend §5's and Appendix E's passages on placement and E.2.6's registration.
  Add an operator's page to `docs/runbooks/` only if that directory holds one for the other switches.
- [ ] **Step 4: Run what `docs/harness-local.md` *Ship checks* names for class C, `deploy/helm/smoke.sh`, the Ordering
  suites and `Common.Web.Tests`.** Expected: pass.
- [ ] **Step 5: Commit** — `feat(helm): the price rules are mounted and read while Ordering runs`
