# ADR-277 — A long-running process answers its state in one shape, and one gauge says how long past its limit it is (#2527)

**Decision.** A process that outlives a request is asked about one way and
watched one way, whichever service keeps it. **Asked**: its read answers
`ProcessState` in `Common.Application`, which is the process's name, the
instance's id, its state, since when, and what it is still owed, and a service
adds members of its own beside those. `MapProcessState` in `Common.Web` maps the
read, 404 where no instance is kept, and the service names the permission.
**Watched**: the service implements `IProcessStats` in `Common.Infrastructure`,
with a limit for every state, and `ProcessMetrics` publishes
`business.process.overdue`, the seconds past that limit of the longest-waiting
instance, by process and state, or zero. One rule, `StuckProcess`
([§13.6](../13-observability.md)), pages on any value above it.

**Ordering's saga is the first.** Its read
([§9.6](../09-messaging.md)) keeps the names it had, beside the shared ones. A
state's limit is `FulfilmentProcessStats.Margin` past the longest timer armed
in it, read from the same options the saga takes its delays from.

**Privacy's erasure request is older and stays as it is.** It outlives a request
too, and keeps its own read and its own overdue alert (ADR-092). Each request
carries the date it is due, which no limit for a state can say, and its read
answers who has not replied beside what each holder said.

**Why.** Each process so far had a read and an alert of its own, and the next
service would have invented its own names for the same four facts, so an
operator's tool would learn each. The saga's alert was worse off: its states and
thresholds were in the rule, and it was not loaded, because the gauge it read
did not exist. `StuckProcess` replaces that saga-age condition, which ADR-256
cites, and the gauge is the signal ADR-064 records as owed. **The gauge is the
time past a limit and not an age**, since an age needs its threshold in the
rule, and the saga's waits run from minutes to days: the rule would name every
state of every process and be wrong the day one moved. Publishing the limit as a
second gauge for the rule to subtract was rejected, because a rule over two
series is silent when either is missing. **It counts from the state and not from
the start**, so a wait is judged against its own timer whatever came before it,
and an hour past that timer is the same margin for each, where the old rule gave
the despatch wait a day. Renaming the read's fields was rejected, because a
client in another repository reads them. `process.` was not taken as the
instrument's prefix: it is OpenTelemetry's for the operating system's.
**Consequences.** Three values appear twice in the saga's read for as long as a
client reads the older names. The saga table's one index is keyed by state and
entry in place of start, so every transition now moves an index row where it
updated one, and the gauge reads it once a state on every collection from every
replica. An instance with no entry time, written by a release before the
column, counts from its start, so it can be reported early by the waits before
its state, which the margin is longer than. **A limit is only as good as its
list**: a state a service leaves out is watched by nothing, and no gate in the
building block can know a service's states. Nothing makes a service register a
process at all. The alert is one for every process and its runbook is the
saga's, so a service that registers another brings the procedure for it.

**Amended by
[ADR-425](ADR-425-the-saga-waits-for-a-payment-until-the-orders-price-is-no-longer-held-3195.md)**:
the limit of `AwaitingPayment` is the margin past the longer of its timer's delay
and `PriceHoldRules.OverallLimit`, read as the host runs, since an extension arms
the timer again without leaving the state.

**Amended by
[ADR-428](ADR-428-an-order-whose-price-changed-is-paid-anew-3196.md)**:
the limit of `AwaitingPrice` is the margin past `PriceHoldRules.OverallLimit` and
`PaymentTimeoutDelay` together, since the second wait there begins as the first
ends.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
