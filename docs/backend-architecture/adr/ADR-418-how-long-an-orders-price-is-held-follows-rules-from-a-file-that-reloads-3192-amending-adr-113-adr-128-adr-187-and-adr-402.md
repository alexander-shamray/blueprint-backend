# ADR-418 — How long an order's price is held follows rules from a file that reloads (#3192), amending ADR-113, ADR-128, ADR-187 and ADR-402

**Decision.** An order is placed with a time until which its prices are held, by rules an operator changes while
Ordering runs. The hold is off as shipped, and an order placed while it is off is held to no time.

1. **The rules.** A rule names a currency, a measure, the band of amounts it covers and a window. A line takes the
   shortest window of the `UnitPrice` rules that match its price, or the default window where none does. The order takes
   the shortest of its lines' and of the `OrderTotal` rules that match its total (`PriceHoldRules.WindowFor`).
2. **What the order stores.** Its deadline, `PriceHeldUntil`; the window itself, `PriceWindow`; the latest any wait of
   the unpaid order may run to, `PriceLimit`; and the number of its payment attempt. `OrderPlaced` carries the first and
   the third. A later change of the rules moves none of them. A quote is held to no time.
3. **The file.** The rules come from one file, `Ordering:PriceHold:File`, read by the `SwitchFile` that
   [ADR-113](ADR-113-an-operator-switches-a-receive-endpoint-or-a-worker-off-from-a-file-that-reloads-and-no-feature-flag-library-is-adopted-954.md)'s
   switches are read by. It contributes the section's own five keys and no other. The host refuses to start where any
   other source sets a rule.
4. **What a reload is held to.** `PriceHoldOptionsValidator` judges the values and not only the syntax. A file that does
   not parse, one outside the bounds and one that is gone each leave the rules last read in force and log an Error. A
   host that starts on a file that does not parse or is outside the bounds does not start. Nor does one whose
   `Saga:StockTimeoutDelay` is not under the least window, with the hold off as well as on, since turning it on is
   checked by no restart.
5. **The chart.** Ordering's chart renders `priceHold` as a ConfigMap, mounted as a directory, and leaves it out of the
   pod's checksum. Each release renders its own, so a canary follows its own values.
6. **What both tracks can read.** A key or a rule's member is never renamed. A new `Measure` is stated in the values one
   release after the one that reads it, since an older pod refuses the whole file for it. No path is held empty by
   [ADR-126](ADR-126-the-rollout-keeps-a-values-path-empty-while-either-track-serves-a-revision-older-than-the-one-its-descriptor-names-1059.md):
   a release older than this one reads none of `priceHold` and places its orders held to no time, as it always did.

**Why.** Nothing limited how long a shop stood by the price of an unpaid order. A rise costs more on an expensive
product than on a cheap one, so one window for all would be too long for the first or too short for the second. The
shortest window wins because one expensive line is enough to lose the shop money.

The limits are bounds an operator meets in a hurry. No window is under the ten minutes a customer needs to pay, the
overall limit leaves room after the longest window for an answer and a payment, and the saga's wait for stock ends
before the least window does. Each value has an upper bound too, `OrderFulfilmentTimeouts.MaximumDelay`, because a
deadline past the last date the type holds would fail the checkout.

A removed switch file means that nothing is off, which is the safe answer for a switch. For these rules it would be the
defaults, with the hold off, which no operator asked for by losing a file. That is why this file is told apart from an
absent one and the switches' is not. A list from two sources merges item by item into rules nobody wrote, so only one
source may state it.

`IOptionsMonitor` was rejected: it validates as it is read, so a bad file would fail the checkouts that follow it. A
window was not stored as SQL's `time`, which stops short of a day and would fail an order whose rule says more. It is
kept in ticks.

**Consequences.** Until the hold is acted on, a deadline is only stated: no payment is stopped by it and no new price is
put to anyone. An operator leaves `priceHold.enabled` off until a release that acts on it is on every pod. The BFF of
[ADR-416](ADR-416-the-buyers-order-shows-until-when-its-price-is-held-and-the-new-price-put-to-them-3190.md)
has to be on every pod before that, as it says.

The Error line is the only sign that a file was refused. Ordering has no `operator-switches` check, and its pods may
hold different rules until each has read the file, or for longer where one restarted and another kept what it had. A pod
that restarts on a refused file does not start, so a bad file is mended before the next rollout.

To turn the hold off an operator states it off. Deleting the file changes nothing in a running pod.

The chart checks shapes and leaves the bounds to the host, which knows the saga's wait for stock. A value the chart
renders can still be one the host refuses.

**Amends**
[ADR-113](ADR-113-an-operator-switches-a-receive-endpoint-or-a-worker-off-from-a-file-that-reloads-and-no-feature-flag-library-is-adopted-954.md),
under which a chart that is not suspendable mounted no such file and a file that reloads only switched something off,
[ADR-128](ADR-128-the-sagas-five-timeout-delays-are-options-bound-from-configuration-1072.md),
under which the wait for stock could be as long as any other of the saga's,
[ADR-187](ADR-187-a-switch-file-contributes-only-its-switchs-keys-1681-amending-adr-113-and-adr-119.md),
whose files were two, and
[ADR-402](ADR-402-a-switch-file-that-does-not-parse-keeps-the-switches-last-read-3077-amending-adr-113-adr-115-and-adr-119.md),
under which only a file that did not parse kept what was last read, and a removed one kept nothing. Each is
otherwise unchanged.

**Amended by
[ADR-428](ADR-428-an-order-whose-price-changed-is-paid-anew-3196.md)**:
`PriceLimit` is the latest a hold or a proposal may run to. The saga's wait for a payment's end, and for the order's
answer to an expired price, may pass it.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
