# Price hold part 2b: the notices — implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or
> superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A customer is told that the price of their unpaid order rose and by when to answer, or that it fell and was
applied, and a cancellation for either new reason says why.

**Architecture:** Two notices built as the amendment notice is (ADR-336): an intake handler, a template key, texts in
each language and channel. The deadline needs a time of day in a text, which the parameters cannot carry today.

**Tech Stack:** .NET 10, MassTransit, the Notifications template set, xUnit, Shouldly.

**Spec:** [`../specs/2026-12-28-price-hold-design.md`](../specs/2026-12-28-price-hold-design.md), section 7,
*Notifications*. **Read [`2026-12-28-price-hold-series.md`](2026-12-28-price-hold-series.md) first.**

## Global Constraints

- Class **C+D**, as #2750 was. Part 2a is merged: its contracts are used as they are on `main`.
- Languages `en`, `kk`, `ru`; channels email, push and SMS: nine files a key. A key missing one stops the host.
- Push and SMS name nothing but `{OrderId}` (`TemplateKeys.LockScreenPlaceholders`).
- A shipped text is never reworded: a resend renders the version it was stamped with. New lines in a `reasons` file are
  additions.
- 120 columns, British spelling, comments of at most five lines; `.cs` files are CRLF, no BOM.

## Review Focus

- **A replica of the release before reads a row this one wrote.** Rows of the new parameter version must not fail it for
  good. Task 1.
- **A re-pricing after the customer agreed** must send no "the price fell" notice, and nor must one that changed
  nothing. Task 2.
- **The time is read in the customer's place**, not in UTC, or it misleads by hours. Task 1.
- **The proposal has closed before its notice is sent.** Say nothing rather than ask for an answer that is refused.
  Task 2.
- **An unknown reason code** still renders the general phrase. Task 3.

---

### Task 1: A time in a text

**Files:**
- Modify: under `src/Services/Notifications/Notifications.Application`: `Rendering/ParametersFormat.cs`,
  `NotificationParameters`, the renderer and `TemplateKeys.cs`
- Test: `tests/Notifications.Application.Tests/TemplateRendererTests.cs`, and the parameters' own tests

**Interfaces, produced:** `NotificationParameters` gains `DateTimeOffset? AnswerBy` and `decimal? PreviousAmount`,
shown as `Amount` is, in the row's own `Currency`; placeholders `{AnswerBy}` and `{PreviousAmount}`.

- [ ] **Step 1: Read how `{Date}` finds its zone and culture**, and which version rule `ParametersFormat` states. Write
  the failing tests: a row of version 1 reads as before; one with a new member is written as version 2 and read back;
  `{AnswerBy}` renders the date and the time to the minute in each language, in the zone `{Date}` uses, with the zone
  named where that zone is not the customer's own.
- [ ] **Step 2: See them fail, implement, see them pass.** Write version 2 only for a row that uses a new member, so
  every other notice stays readable by the release before.
- [ ] **Step 3: Say in the ADR what an old replica does with a version 2 row**, from the code: if it marks the row
  failed for good, the notices wait for full roll-out, which the switch in Ordering already gives.
- [ ] **Step 4: Commit** — `feat(notifications): a text can say by what time to answer`

### Task 2: The two notices

**Files:**
- Create: `Intake/OrderPriceProposedHandler.cs`, `Intake/OrderRepricedHandler.cs`; eighteen texts under `Templates/`
- Modify: `Rendering/TemplateKeys.cs`, `Preferences/ConsentVocabulary.cs` (`ServiceTopics`, `IsAlwaysSent`),
  `Delivery/SendRules.cs`; `Notifications.Infrastructure/Messaging/DependencyInjection.cs`;
  `src/BFF/Web.Bff/Preferences/PreferenceRules.cs`; the comment in `Notifications.Api/Protos/preferences.proto`;
  `deploy/compose/rabbitmq/definitions.json`
- Test: `IntakeMappingTests.cs`, `ConsentRulesTests.cs`, `TemplateSetTests.cs`, `TemplateRendererTests.cs`,
  `PreferenceHandlerTests.cs`; `tests/Notifications.Worker.Tests` `MessagingRegistrationTests.cs`,
  `NotificationsEventsTests.cs`

**Interfaces, produced:** `TemplateKeys.OrderPriceProposed = "order-price-proposed"`,
`TemplateKeys.OrderPriceLowered = "order-price-lowered"`.

- [ ] **Step 1: Write the failing tests.**

  | Event | Notice |
  |---|---|
  | `OrderPriceProposed` | `order-price-proposed`, with both totals and `ExpiresAt` |
  | `OrderRepriced`, no `ProposalId`, total below `PreviousTotalAmount` | `order-price-lowered`, with both totals |
  | `OrderRepriced` with a `ProposalId` | none |
  | `OrderRepriced`, the totals equal, or no `PreviousTotalAmount` | none |
  | Either, twice | one row a channel |

  Both keys are always sent, beside the amendment's. A proposal notice due after its `AnswerBy` is not sent.
- [ ] **Step 2: See them fail, implement, see them pass.** The handlers copy `OrderAmendmentProposedHandler`, on
  `notifications-amendment-events`. The end of a proposal is read from its deadline alone; consume no closing event.
- [ ] **Step 3: Write the texts.** The email of the first, in English; the others say the same:

  ```
  The price in your order has changed
  Your order {OrderId} was {PreviousAmount} {Currency} and is now {Amount} {Currency}.
  Open the order to agree and pay, or to cancel it.
  Answer by {AnswerBy}, or the order will be cancelled.
  ```

  The second says the new total is lower, was applied, and needs no answer. Read the amendment texts in `kk` and `ru`
  first and keep their terms and form of address.
- [ ] **Step 4: Run both Notifications suites, and `PreferenceRules`' tests in `Web.Bff.Tests`.** Expected: pass.
- [ ] **Step 5: Commit** — `feat(notifications): a customer is told that the price of an unpaid order changed`

### Task 3: The reasons, the ADR and the chapter

- [ ] **Step 1: Write the failing tests** for `price_declined` ("the price changed and was not agreed") and
  `price_unanswered` ("the price changed and no answer came in time") in three languages. A cancellation by
  `price_declined` also happens where the new total is above what a checkout takes, so the phrase must not say that the
  customer refused.
- [ ] **Step 2: Add both to `TemplateKeys.CancellationCodes` and each `order-cancelled.v1.*.reasons.txt`.** Check
  whether `SendRules.PaymentWaitLapsed`, which knows `payment_timeout` alone, should hold for either; both leave the
  buyer without an order they did not cancel themselves, so read its reason and record the answer.
- [ ] **Step 3: Write the ADR** (amends ADR-336) and amend Appendix E's Notifications rows and §11's list of reasons.
  `docs/personal-data.md` says what the notification log's parameters hold: add the previous total there if the current
  one is listed.
- [ ] **Step 4: Run what `docs/harness-local.md` *Ship checks* names for class C, both suites, and `Platform.slnx` with
  `--filter "Category!=Integration"`.** Expected: pass.
- [ ] **Step 5: Commit** — `feat(notifications): a cancellation says that a price was not agreed`
