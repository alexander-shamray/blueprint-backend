# Payments Acquiring, PR 1: A Domain-Free Provider Port — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use
> superpowers:subagent-driven-development (recommended) or
> superpowers:executing-plans to implement this plan task-by-task. Steps use
> checkbox (`- [ ]`) syntax for tracking.

**Goal:** Reshape Payments' provider port so that its types carry no
dependency on `Payments.Domain` and its operations bear the names the rest
of the acquiring work builds on, with no change on the wire.

**Architecture:** The port in `Payments.Application/Provider/` is the seam
between the service and any provider (spec section 10, rules 1 and 2).
This PR renames its first operation from authorise to start, replaces the
domain's `OrderId` in its records with a `Guid`, and pins the rule with an
architecture test. `HttpPaymentProvider` keeps speaking protocol version 1.

**Tech Stack:** .NET 10, C# 14, xunit.v3, Shouldly, NetArchTest,
WireMock.Net 2.31.0, Testcontainers.

**Spec:**
[`../specs/2026-12-04-payments-acquiring-design.md`](../specs/2026-12-04-payments-acquiring-design.md)

## Amended during execution

The rename this plan describes did not happen in this PR. ADR-053 and
`docs/personal-data.md` cite `AuthorisationRequest` by symbol, and an ADR is
never rewritten, so the claim under *File structure* that no document
names the renamed symbols was wrong. PR 1 keeps `AuthorisationRequest`,
`AuthorisationResult` and `AuthoriseAsync`, and does only what the spec's
section 6.1 asks: `OrderId` in the port's two request records is a `Guid`,
and the architecture rule of Task 1 holds it. The rename to `Start*`
moves to PR 2, whose ADR supersedes the citation. Review Focus items 1
and 4 are pinned at the unit level, in `AuthorisationResultTests`, where
the key is built; the existing wire tests already assert the header.

## Global Constraints

- `docs/change-locality.md`, `docs/style-guide.md`: British spelling, prose
  at 80 columns, code at 120, CRLF line endings, a comment says why and
  cites its owner.
- Exact pins only; a warning is a failed build (ADR-019).
- No type, option, route or document names a country, bank or provider.
- Commits and the pull request follow `docs/harness/working-rules.md`.
- The port's types "use primitives and the port's own records, with no
  reference to `Payments.Domain`" (spec section 6.1).
- Behaviour-preserving: every existing test passes with changes limited to
  the renamed symbols.

## Review Focus

1. **The idempotency key on the wire.** It stays `authorise:{OrderId}` and
   `void:{OrderId}` while the adapter speaks version 1. A changed key makes
   a redelivery in flight across the deployment a second authorisation.
   Pinned by Task 2, step 1.
2. **The typed-client name.** `AddHttpClient<IPaymentProvider, …>` names
   the client `IPaymentProvider`; the journey host and
   `ConsumerCallRuleTests` depend on it. The interface is not renamed.
   Pinned by the existing `ConsumerCallRuleTests`.
3. **The test seam.** `PausingPaymentProvider` wraps the port; a method it
   fails to forward would let a race test pass without pausing. Pinned by
   Task 2, step 3.
4. **The order id's form in the key.** `Guid.ToString()` and the former
   `OrderId.Value` interpolation must render the same text (format `D`).
   Pinned by Task 2, step 1.
5. **Nothing else moved.** `ThirdPartyText`, `PathSegment` and the status
   mapping in `HttpPaymentProvider` are untouched; the existing
   `HttpPaymentProviderTests` are the proof and none is weakened.

## The PR sequence this plan opens

Each later PR gets its own plan when it is reached, as the first Payments
series did. The names below are fixed here so the plans agree.

| PR | Delivers | Names it fixes |
|---|---|---|
| 1 (this plan) | Domain-free port (the rename moved to PR 2; see *Amended during execution*) | — |
| 2 | The rename to `StartAsync`, `StartRequest` and `StartResult`; channels, protocol version 2, the remaining port operations, simulator mappings, protocol document, the ADR for channels and the protocol | `ProviderCapabilities`, `CaptureAsync`, `RefundAsync`, `GetAsync`, `ReadNotification`, `Payments:DefaultChannel`, `Payments:Channels:<name>:*` |
| 3 | `Pending` intent, Start outside the lock, the action read and its gateway route, the ADR superseding ADR-218 | `PaymentActionRequired`, `GET /v1/payments/{orderId}/action` |
| 4 | Notification ingress, notification log, the stateful simulator | `POST /v1/payments/notifications/{channel}` |
| 5 | `Payments.Worker`, reconciliation, the worker's ADR | — |
| 6 | Capture on `ShipmentDispatched`, `CapturePayment`, review flag | `PaymentCaptured`, `PaymentCaptureFailed` |
| 7 | Refund command, admin endpoint, runbook | `RefundPayment`, `PaymentRefundFailed` |
| 8 | Conformance suite image, alerts and runbooks | — |

PR 2 changes the idempotency key to `start:{OrderId}` together with the
protocol version; its plan owns the rollout rule for redeliveries in
flight.

## File structure

As first written. *Amended during execution* says which rows did not
happen: no file was renamed and no `Start*` type exists after this PR.

| File | Change |
|---|---|
| `src/Services/Payments/Payments.Application/Provider/StartRequest.cs` | Create; replaces `AuthorisationRequest.cs` |
| `src/Services/Payments/Payments.Application/Provider/StartResult.cs` | Create; replaces `AuthorisationResult.cs` |
| `src/Services/Payments/Payments.Application/Provider/VoidRequest.cs` | Modify: `Guid OrderId` |
| `src/Services/Payments/Payments.Application/Provider/IPaymentProvider.cs` | Modify: `StartAsync` |
| `src/Services/Payments/Payments.Infrastructure/Provider/HttpPaymentProvider.cs` | Modify: implement `StartAsync`; wire unchanged |
| `src/Services/Payments/Payments.Application/Intents/AuthorisePayment/AuthorisePaymentHandler.cs` | Modify: the call at `:72` and the switch at `:80-87` |
| `src/Services/Payments/Payments.Application/Orders/RecordOrderCancelled/RecordOrderCancelledHandler.cs` | Modify: the call at `:33` |
| `tests/Payments.Application.Tests/ArchitectureTests.cs` | Add one rule |
| `tests/Payments.Api.Tests/HttpPaymentProviderTests.cs` | Rename call sites; add one test |
| `tests/Payments.TestSupport/PausingPaymentProvider.cs` | Forward `StartAsync` |
| `tests/Payments.Application.Tests/AuthorisePaymentHandlerTests.cs`, `RecordOrderCancelledHandlerTests.cs` | Update each `FakeProvider` |

No chapter, ADR or deployment file changes: no document names
`AuthoriseAsync`, and ADR-055, ADR-070 and ADR-218 cite `IPaymentProvider`,
which keeps its name.

---

### Task 1: The port depends on nothing in the domain

**Files:**
- Test: `tests/Payments.Application.Tests/ArchitectureTests.cs`
- Create: `src/Services/Payments/Payments.Application/Provider/StartRequest.cs`
- Create: `src/Services/Payments/Payments.Application/Provider/StartResult.cs`
- Modify: `src/Services/Payments/Payments.Application/Provider/VoidRequest.cs`
- Modify: `src/Services/Payments/Payments.Application/Provider/IPaymentProvider.cs`
- Delete: `AuthorisationRequest.cs`, `AuthorisationResult.cs` in the same
  directory

**Interfaces:**
- Produces:

```csharp
public sealed record StartRequest(Guid OrderId, Guid PayerId, decimal Amount, string Currency)
{
    public string IdempotencyKey => $"authorise:{OrderId}";
}

public abstract record StartResult
{
    private StartResult() { }
    public sealed record Authorised(string Reference) : StartResult;
    public sealed record Declined(string Reason) : StartResult;
}

public sealed record VoidRequest(Guid OrderId, string Reference)
{
    public string IdempotencyKey => $"void:{OrderId}";
}

public interface IPaymentProvider
{
    Task<StartResult> StartAsync(StartRequest request, CancellationToken ct);
    Task VoidAsync(VoidRequest request, CancellationToken ct);
}
```

- [ ] **Step 1: Write the failing architecture test**

In `tests/Payments.Application.Tests/ArchitectureTests.cs`, in the style of
the rule at `:50`:

```csharp
[Fact]
public void The_provider_port_has_no_dependency_on_the_domain()
{
    TestResult result = Types.InAssembly(typeof(IPaymentProvider).Assembly)
        .That().ResideInNamespace("Payments.Application.Provider")
        .ShouldNot().HaveDependencyOn("Payments.Domain").GetResult();

    result.IsSuccessful.ShouldBeTrue($"leaked: {string.Join(", ", result.FailingTypeNames ?? [])}");
}
```

- [ ] **Step 2: Run it and see it fail**

Run: `dotnet test tests/Payments.Application.Tests --filter "FullyQualifiedName~The_provider_port_has_no_dependency_on_the_domain"`
Expected: FAIL, naming `AuthorisationRequest` and `VoidRequest`.

- [ ] **Step 3: Reshape the port**

Create the two records, change `VoidRequest` and `IPaymentProvider` to the
shapes under *Interfaces*, and delete the two replaced files. Keep each
type's existing XML summary, reworded only where it named the old symbol;
`StartRequest`'s summary keeps the ADR-028 citation. The key keeps the word
`authorise` because the wire is version 1; say so in one remark citing the
spec's section 6.3.

- [ ] **Step 4: Leave the build red on purpose**

Run: `dotnet build src/Services/Payments/Payments.Application`
Expected: FAIL in the two handlers only. Task 2 closes it; do not commit
between the tasks.

### Task 2: Callers, adapter and test seams follow the port

**Files:**
- Modify: `AuthorisePaymentHandler.cs`, `RecordOrderCancelledHandler.cs`,
  `HttpPaymentProvider.cs` (paths under *File structure*)
- Modify: `tests/Payments.TestSupport/PausingPaymentProvider.cs`
- Modify: the two `FakeProvider` classes
- Test: `tests/Payments.Api.Tests/HttpPaymentProviderTests.cs`

**Interfaces:**
- Consumes: Task 1's four types.
- Produces: nothing new; PR 2 builds on Task 1's names.

- [ ] **Step 1: Write the test that pins the wire**

In `HttpPaymentProviderTests`, using the fixture's existing `Provider()`
and `Calls(path)` helpers:

```csharp
[Fact]
public async Task The_start_and_void_keys_on_the_wire_are_the_ones_version_1_has_always_sent()
{
    var orderId = Guid.Parse("7d1f3c0a-5b1e-4c58-9a51-2f6f1f0c9b11");

    StartResult verdict = await Provider().StartAsync(
        new StartRequest(orderId, Guid.NewGuid(), 10.00m, "GBP"), TestContext.Current.CancellationToken);
    var authorised = verdict.ShouldBeOfType<StartResult.Authorised>();
    await Provider().VoidAsync(
        new VoidRequest(orderId, authorised.Reference), TestContext.Current.CancellationToken);

    Calls("/v1/authorisations").Single().RequestMessage.Headers!["Idempotency-Key"].Single()
        .ShouldBe("authorise:7d1f3c0a-5b1e-4c58-9a51-2f6f1f0c9b11");
    Calls($"/v1/authorisations/{authorised.Reference}/void").Single().RequestMessage.Headers!["Idempotency-Key"]
        .Single().ShouldBe("void:7d1f3c0a-5b1e-4c58-9a51-2f6f1f0c9b11");
}
```

Adapt the helper calls to their real signatures; the two asserted strings
are fixed.

- [ ] **Step 2: Move the adapter and the handlers**

- `HttpPaymentProvider`: rename `AuthoriseAsync` to
  `StartAsync(StartRequest, CancellationToken)` returning `StartResult`;
  the body, paths, status mapping and `ToMinor` are unchanged.
- `AuthorisePaymentHandler:72`: build
  `new StartRequest(order.Value, record.CustomerId!.Value, command.Amount, command.Currency)`
  and switch on `StartResult.Authorised` and `StartResult.Declined`.
- `RecordOrderCancelledHandler:33`:
  `new VoidRequest(order.Value, intent.Reference!)`.
- Rename every remaining call site in `tests/Payments.*` and
  `tests/Platform.IntegrationTests`.

- [ ] **Step 3: Move the test seams**

`PausingPaymentProvider` forwards `StartAsync` through the same gate
`AuthoriseAsync` used. Both `FakeProvider` classes implement `StartAsync`.
Confirm the pause still bites:

Run: `dotnet test tests/Payments.Api.Tests --filter "FullyQualifiedName~Pausing|FullyQualifiedName~Race"`
Expected: PASS, with the same test count as on `main`. If the filter
matches nothing, run the class that uses `ProviderGateSeam` instead and
record its name in the PR body.

- [ ] **Step 4: Run the service's suites**

Run: `dotnet test Platform.slnx --filter "FullyQualifiedName~Payments"`
(needs the Docker daemon).
Expected: PASS, including Task 1's rule, Step 1's test and
`ConsumerCallRuleTests`.

- [ ] **Step 5: Run the journey and the gates**

Run: `dotnet test tests/Platform.IntegrationTests`
Run: `dotnet format whitespace --folder --verify-no-changes`
Run: `py -3.12 .github/comment-gate/comment_gate.py --base origin/main`
Run: `py -3.12 .github/locality-gate/locality_gate.py`
Expected: each exits 0.

- [ ] **Step 6: Commit**

One commit for Tasks 1 and 2, since the build is red between them:

```bash
git add src/Services/Payments tests/Payments.Application.Tests tests/Payments.Api.Tests \
    tests/Payments.TestSupport tests/Platform.IntegrationTests
git commit -m "refactor(payments): a provider port with no dependency on the domain"
```

The body cites the spec's section 10 and says the wire is unchanged.
