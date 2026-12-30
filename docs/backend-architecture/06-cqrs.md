# 6. CQRS

## 6.1 What CQRS means here

Command Query Responsibility Segregation means the write path and the read path
use different models. It does not require different databases, event sourcing,
or eventual consistency. Those are options that CQRS *enables*, not requirements
it imposes.

The blueprint uses two levels and shows how to move between them:

| | Level 1 — Logical CQRS | Level 2 — Physical split |
|---|---|---|
| Write model | EF Core, aggregates | EF Core, aggregates |
| Read model | Dapper over the same tables/views | Dedicated denormalised tables or Redis |
| Store | One database | Write DB + read store |
| Sync | None needed | Projections from events |
| Consistency | Strong | Eventual |
| Used by | A service whose reads stay on its own tables | A service that projects another's events (section 6.6, and [§3.2](03-bounded-contexts.md)'s joined reads); the roster is [E.4.1](appendix-e-reference-domain.md#e41-the-level-each-service-reads-at) |

**Start at level 1.** It gives most of the benefit — the write model stays
clean, queries stay fast — at none of the operational cost. Escalate only where
measurement justifies it.

## 6.2 The dispatcher

MediatR is the conventional choice and moved to a commercial licence in 2025.
The functionality it provides here is roughly eighty lines. Writing them removes
a licence obligation, a dependency, and a layer of reflection-driven indirection
that makes stack traces harder to read.

```csharp
namespace Common.Application;

public interface ICommand<out TResult>;
public interface IQuery<out TResult>;

public interface ICommandHandler<in TCommand, TResult>
    where TCommand : ICommand<TResult>
{
    Task<TResult> HandleAsync(TCommand command, CancellationToken ct);
}

public interface IQueryHandler<in TQuery, TResult>
    where TQuery : IQuery<TResult>
{
    Task<TResult> HandleAsync(TQuery query, CancellationToken ct);
}

public delegate Task<TResult> NextDelegate<TResult>();

public interface IPipelineBehavior<in TRequest, TResult>
{
    Task<TResult> HandleAsync(TRequest request, NextDelegate<TResult> next, CancellationToken ct);
}

public interface IDispatcher
{
    Task<TResult> SendAsync<TResult>(ICommand<TResult> command, CancellationToken ct = default);
    Task<TResult> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken ct = default);
}
```

The implementation, `Common.Application/Dispatcher.cs`, caches one invoker
instance per concrete request type, result type and kind, so the reflection
cost is paid once per combination rather than per call:

```csharp
private static readonly ConcurrentDictionary<(Type Request, Type Result, Type Kind), object> Invokers = new();

private static Invoker<TResult> GetInvoker<TResult>(Type requestType, Type openInvoker) =>
    (Invoker<TResult>)Invokers.GetOrAdd(
        (requestType, typeof(TResult), openInvoker),
        static key => Activator.CreateInstance(key.Kind.MakeGenericType(key.Request, key.Result))!);
```

Each invoker resolves its handler, then wraps it in the behaviours in reverse,
so the first-registered behaviour is the outermost. `CommandInvoker` and
`QueryInvoker` are identical but for the handler interface they resolve:

```csharp
foreach (IPipelineBehavior<TCommand, TResult> behavior in services
    .GetServices<IPipelineBehavior<TCommand, TResult>>()
    .Reverse())
{
    NextDelegate<TResult> next = pipeline;
    pipeline = () => behavior.HandleAsync(typed, next, ct);
}
```

> **The request type alone is not a key, and the two collisions it admits fail
> differently.** `ICommand<T>` is an ordinary generic interface, so one record
> may implement it twice under different results — and may implement
> `ICommand<T>` and `IQuery<T>` under the same one. The first case throws an
> `InvalidCastException` from inside the dispatcher, naming neither the request
> nor the reason. **The second throws nothing at all**: both invokers derive
> from `Invoker<TResult>`, so the cast succeeds and the query quietly runs the
> command's handler through the command's behaviours — a read inside a
> transaction, which is the defect §6.3 constrains `TransactionBehavior` to
> avoid. A three-part key costs a tuple hash on a path that was already doing a
> dictionary lookup.

`Dispatcher` is `internal`, so a service cannot name the type and cannot write
its own `AddScoped` line. `Common.Application` registers it:

```csharp
public static class DependencyInjection
{
    extension(IServiceCollection services)
    {
        public IServiceCollection AddDispatcher()
        {
            services.AddScoped<IDispatcher, Dispatcher>();
            return services;
        }
    }
}
```

A C# 14 **extension block**, not a `this`-parameter extension method. The
receiver is named once on the block and every member inside it reads
`services` directly, which is what makes its members worth grouping — they
extend the same type for the same reason, and the classic form repeats
`this IServiceCollection services` on each. Call sites are identical
either way: `services.AddDispatcher()` binds the same.

Scoped, because handlers are. A singleton dispatcher would capture the root
provider, and every request would share one handler instance — and one
`DbContext` behind it once [§7.2](07-persistence.md) puts one there. The
constructor takes an `IServiceProvider` and the scope it is resolved from is
the one it hands to the invokers, so the lifetime is not a preference.

Registration scans the assembly once at startup. Every pluggable interface must
be scanned — one that exists but is never registered resolves to an empty
collection or throws at first use, and neither failure points at the omission.

The list is declared **once**, in `Common.Application`, and both the scan and
the test below read it, so adding an interface means editing one place, not
remembering two:

```csharp
namespace Common.Application;

/// <summary>
/// Every open generic the container is expected to discover by convention.
/// Adding a pluggable interface means adding it here — and nowhere else.
/// </summary>
public static class PluggableInterfaces
{
    public static readonly IReadOnlyList<Type> All =
    [
        typeof(ICommandHandler<,>),          // §6.2 — HTTP and message-borne
        typeof(IQueryHandler<,>),            // §6.5
        typeof(IProjectionHandler<>),        // §7.5 — local outbox lane
        typeof(IIntegrationEventHandler<>),  // §9.4 — broker lane
        typeof(ICommandMessageMapper<,>)     // §9.4 — wire contract → command

        // IPipelineBehavior<,> is deliberately absent. Registration order is
        // pipeline order (§6.3), and a scan gives no ordering guarantee —
        // behaviours are registered explicitly and asserted by a test.
    ];
}

/// <summary>Maps an inbound command contract to its application command.</summary>
public interface ICommandMessageMapper<in TMessage, out TCommand>
    where TMessage : class
{
    TCommand Map(TMessage message);
}
```

```csharp
// A member of the same extension block as AddDispatcher above.
public IServiceCollection AddPluggableFrom(Assembly assembly) =>
    // One pass over every family: a pass per family registers a class that implements two of them twice.
    services.Scan(scan => scan
        .FromAssemblies(assembly)
        .AddClasses(c => c.AssignableToAny(PluggableInterfaces.All))
        .AsImplementedInterfaces()
        .WithScopedLifetime());
```

**Each layer scans itself.** Handlers do not all live in Application: the
projections in §6.6 write SQL, the cache invalidators
[§8.4](08-caching-redis.md) describes sit beside them in Infrastructure,
brought by the first cached read (the reference domain's is in E.3.3), and
the command mappers convert wire contracts. Scanning one assembly registers
some handlers and silently skips the rest, which is the §6.2 trap
with a wider blast radius — so both registration methods call it:

```csharp
// <Service>.Application/DependencyInjection.cs
services.AddPluggableFrom(typeof(DependencyInjection).Assembly);   // §6.2

// <Service>.Infrastructure/DependencyInjection.cs
services.AddPluggableFrom(typeof(DependencyInjection).Assembly);
```

> **Trap — the handler that was never registered.** Nothing in C# requires an
> implemented interface to be resolvable. `GetServices<IProjectionHandler<T>>()`
> returning empty is indistinguishable from "this event has no projection", so
> the message is marked processed having done nothing and the monitoring stays
> green. [§9.4](09-messaging.md) closes this by throwing when a `Local` row finds no handler,
> and the registration test below catches it at build time instead.
>
> The trap has a second form worth naming: a *list* of interfaces duplicated
> between the registration and the test that guards it. Both copies drift
> together or not at all, and the guard silently stops covering whatever the
> newest interface is. One list, two readers.

Three mechanisms guard wiring, and none subsumes the others:

| | Catches | Misses |
|---|---|---|
| **`ValidateOnBuild`** ([§4.2](04-solution-structure.md)) | Anything *depended upon* but unregistered — ports, stores, clients — at startup, for the whole graph | A type nothing depends on. An unregistered `IProjectionHandler` breaks no constructor, so the container starts happily |
| **The registration test** below | An implementation of a scanned interface that never got registered, whether or not anything depends on it | Plain ports — not open generics, so not in `PluggableInterfaces` |
| **`ValidateOnStart`** ([§15.4](15-cicd-deployment.md)) | An options type that is never bound, or bound but missing a `[Required]` value | Anything that is not configuration |

They cover three different failure shapes, and the third is the least obvious:
`IOptions<T>` resolves whether or not it was bound, handing back an empty
instance. So a forgotten `AddOptions` satisfies `ValidateOnBuild`, passes the
registration test, starts the service, and fails as *behaviour* — an empty
Redis key prefix, a token request with no scope.

Worked examples of each: `IProductPriceReader` unregistered fails
`ValidateOnBuild`, because `OrderPricer` needs it.
`ProductPriceProjection` unregistered fails only the test — no constructor names
it, so the container starts as happily as ever. `ServiceIdentityOptions` unbound
fails only `ValidateOnStart` — the container resolves `IOptions<T>` happily and
hands back an empty instance.

**What "fails only the test" does *not* mean is that nothing notices at
runtime.** Here, in the reference domain, `ordering-catalog-events` binds
Catalog's product events ([§9.8](09-messaging.md);
[E.4.2](appendix-e-reference-domain.md#e42-the-registration-scan-and-its-test)),
so `IntegrationEventConsumer<T>` resolves the handler list on every delivery
and **throws** on an empty one — §9.4's "the endpoint binds this type, so
something should handle it". An unregistered
`ProductPriceProjection` is therefore a message on the error queue for each
event it alone handles; a `ProductPublished` still finds
`ProductNameProjection` and `ProductBarcodeProjection` and is acknowledged
with no price written. The
registration test is still the only one of the three *startup* guards that
fires, which is what the row is about. A guard's value is what it catches
before deployment; how loudly the gap announces itself afterwards is a
separate axis.

The test resolves from the real host the integration fixture starts
([§12.4](12-test-strategy.md)), the registration path rather than a test-only
container, and §6.3's two tests do the same. The host runs both layers'
registration methods, which is the property the test depends on: a version that
ran only the Application half would report every Infrastructure handler as
unregistered. The test derives the assemblies from the host's own references
rather than listing them, so a new layer is covered without editing the test
and a test library named like the service is not; it reads the same
`PluggableInterfaces.All` the scan does, so a new interface is covered the
moment it is added there. Here, in the reference domain it is Ordering's, from
`tests/Ordering.Api.Tests/RegistrationTests.cs`
([E.4.2](appendix-e-reference-domain.md#e42-the-registration-scan-and-its-test)):

```csharp
/// <summary>The host and every Ordering assembly it reaches.</summary>
private static List<Assembly> ServiceAssemblies()
{
    List<Assembly> found = [typeof(Program).Assembly];

    for (int next = 0; next < found.Count; next++)
    {
        foreach (AssemblyName reference in found[next].GetReferencedAssemblies())
        {
            if (reference.Name?.StartsWith("Ordering.", StringComparison.Ordinal) == true &&
                found.All(a => a.GetName().Name != reference.Name))
            {
                found.Add(Assembly.Load(reference));
            }
        }
    }

    return found;
}

[Fact]
public void Every_handler_implementation_is_registered()
{
    // Handlers are scoped; resolving them from the root provider throws.
    using IServiceScope scope = fixture.Factory.Services.CreateScope();

    (Type Implementation, Type Service)[] implementations =
    [
        .. ServiceAssemblies()
            .SelectMany(a => a.GetTypes())
            .Where(t => t is { IsAbstract: false, IsInterface: false, ContainsGenericParameters: false })
            .SelectMany(t => t
                .GetInterfaces()
                .Where(i => i.IsGenericType &&
                    PluggableInterfaces.All.Contains(i.GetGenericTypeDefinition()))
                .Select(i => (Implementation: t, Service: i)))
    ];

    implementations.ShouldNotBeEmpty("the scan found no handler, so the loop below would assert nothing");

    foreach ((Type implementation, Type service) in implementations)
    {
        scope.ServiceProvider.GetServices(service).ShouldContain(
            s => s!.GetType() == implementation,
            $"{implementation.Name} implements {service.Name} but is not registered.");
    }
}
```

A companion test asserts that the derived set holds both the Application and
the Infrastructure assembly, because a set that lost a layer would pass the
test above without checking that layer's handlers
([E.4.2](appendix-e-reference-domain.md#e42-the-registration-scan-and-its-test)
names it in the reference domain).

> **Decision — no mediator library.** See [ADR-004](adr/ADR-004-no-mediator-library.md).

## 6.3 Pipeline behaviours

Cross-cutting concerns are behaviours, registered once and applied to every
command. Order matters — they nest outermost-first.

```
Request
  → Logging          (request type, timing, outcome)
  → Validation       (FluentValidation; fails fast before any I/O)
  → Idempotency      (claim this command id, and hand the key down)
  → Transaction      (open, refuse a committed key, handle, dispatch, mark, commit)
      → Handler
```

**One command's own behaviour may sit between Idempotency and Transaction, only
to wait, and what it commits there has to be safe to leave behind.**
`PlaceOrderPricing` is the one there is: it prices the order §6.4 places, which
may ask a third party, and hands the figures to the handler. Outside the
transaction, so no unit is held open across the wire, and inside the claim, so
a replayed command asks nobody. It reads §8.5's marker before it prices, so a
retry that finds its claim gone and its order placed asks nobody either
([ADR-347](adr/ADR-347-an-external-pricing-service-prices-an-order-over-a-neutral-protocol-before-its-transaction-opens-2493.md)).
A third party also holds what the order's discounts consume, under an order id
this behaviour makes before it asks and on a row committed before it asks. Where
no order comes of it, the behaviour gives that back, and a worker does where the
host stopped first
([ADR-352](adr/ADR-352-a-pricing-service-holds-what-an-order-consumes-until-the-order-is-confirmed-or-cancelled-2494.md)).
It is registered for its command alone, and the container returns the open and
the closed registrations in the order they were made.

**Two of those seats are load-bearing, and the order is not a preference.**
Idempotency sits inside Validation so that a malformed command is refused
before the store is asked for anything. The claim is a round trip to Redis
([§8.5](08-caching-redis.md)), and `IdempotencyBehavior` releases it for any
fault raised inside `next()`, a thrown `ValidationException` included — so
the cost of the other order is not a `CommandId` burnt for the window but a
claim taken and released for nothing, and a moment in which a concurrent
duplicate of an invalid command is refused as *concurrent* rather than as
*invalid*. It sits outside Transaction so that the claim is held before any
work starts, which is the fast, atomic exclusion §8.5 argues; the marker
`TransactionBehavior` writes under the same key inside the transaction is
the durable half of that one mechanism
([ADR-037](adr/ADR-037-the-idempotency-marker-is-a-row-in-the-commands-own-transaction.md)),
and neither half is complete alone.

**Behaviours are registered explicitly, in order, and are deliberately not part
of the §6.2 convention scan:**

```csharp
// In AddOrderingApplication, after AddPluggableFrom.
//
// Registration order IS pipeline order — the dispatcher reverses this list so
// the first registered ends up outermost (§6.2). A scan would register them in
// whatever order reflection returns types, which is unspecified, so this one
// interface is excluded from PluggableInterfaces on purpose.
services.AddScoped(typeof(IPipelineBehavior<,>), typeof(LoggingBehavior<,>));
services.AddScoped(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
services.AddScoped(typeof(IPipelineBehavior<,>), typeof(IdempotencyBehavior<,>));
services.AddScoped<IPipelineBehavior<PlaceOrderCommand, Result<Guid>>, PlaceOrderPricing>();
services.AddScoped(typeof(IPipelineBehavior<,>), typeof(TransactionBehavior<,>));
```

> **Unregistered, this fails silently and completely.**
> `GetServices<IPipelineBehavior<…>>()` returning empty is indistinguishable
> from "no behaviours configured", so the dispatcher invokes the handler alone.
> No handler calls `SaveChangesAsync`: on an HTTP command's path its one call
> site is inside `TransactionBehavior`, so a missing registration means
> `PlaceOrderHandler` calls `orders.Add(order)`, returns `Result.Success`, and
> **nothing is ever written**: no order, no outbox row, no saga. The request
> returns 200.
>
> That is the argument for the ordered-registration test below rather than
> trusting five lines to survive a refactor.

```csharp
[Fact]
public void Command_behaviours_are_registered_in_the_documented_order()
{
    using IServiceScope scope = fixture.Factory.Services.CreateScope();

    Type[] actual =
    [
        .. scope.ServiceProvider
            .GetServices<IPipelineBehavior<PlaceOrderCommand, Result<Guid>>>()
            .Select(b => b.GetType())
            .Select(t => t.IsGenericType ? t.GetGenericTypeDefinition() : t)
    ];

    actual.ShouldBe(
        [
            typeof(LoggingBehavior<,>),
            typeof(ValidationBehavior<,>),
            typeof(IdempotencyBehavior<,>),
            typeof(PlaceOrderPricing),
            typeof(TransactionBehavior<,>)
        ],
        "outermost first, as §6.3's pipeline diagram draws it");
}
```

The generic constraints do the rest of the work, and they do not do the same
work: `IdempotencyBehavior` requires `IIdempotentCommand` **and**
`TResult : Result` ([§8.5](08-caching-redis.md)), where `TransactionBehavior`
requires `ICommand<TResult>` and nothing else. A **query** is dropped by all
three — `GetDeliveryAddressQuery` fails both of `IdempotencyBehavior`'s
independently, declaring no `IIdempotentCommand` and returning a
`DeliveryAddressView?` that derives from nothing — so it runs through neither
behaviour. A **command that has not opted
in** is dropped by `IdempotencyBehavior` alone: `CancelOrderCommand` and
`ConfirmStockCommand` are `ICommand<Result>`, and `TransactionBehavior` still
wraps them, which is the whole reason its constraint is `ICommand` rather than
`IIdempotentCommand`. Neither behaviour needs to check.

**The `TResult` constraint is worth its cost, and the cost is silence.** What
needs it is the cast of a rebuilt `Result` back to `TResult` (§8.5) — not
reading `IsFailure`, which `TransactionBehavior` does with a pattern match and
no `TResult` constraint at all. What the constraint buys in the type
system it charges back at the container: a command that opts into
`IIdempotentCommand` and returns anything else is dropped here rather than
rejected, so the seat in the pipeline is simply empty. §8.5 carries a
reflection test over exactly that.

That skipping is a container feature, not a language one — `Microsoft.Extensions
.DependencyInjection` has honoured constraints on open generic registrations
since .NET 7, and on an older container the same registration throws when the
first query resolves rather than quietly omitting the behaviour. A blueprint
that leaves it at "the constraints do the work" is trusting a version note, so
the assertion above has a mirror:

```csharp
[Fact]
public void Queries_run_without_the_transaction_and_idempotency_behaviours()
{
    using IServiceScope scope = fixture.Factory.Services.CreateScope();

    Type[] actual =
    [
        .. scope.ServiceProvider
            .GetServices<IPipelineBehavior<GetDeliveryAddressQuery, DeliveryAddressView?>>()
            .Select(b => b.GetType().GetGenericTypeDefinition())
    ];

    actual.ShouldBe(
        [
            typeof(LoggingBehavior<,>),
            typeof(ValidationBehavior<,>)
        ],
        "queries get logging and validation only (§6.3)");
}
```

Validation:

```csharp
public sealed class ValidationBehavior<TRequest, TResult>(IEnumerable<IValidator<TRequest>> validators)
    : IPipelineBehavior<TRequest, TResult>
{
    public async Task<TResult> HandleAsync(TRequest request, NextDelegate<TResult> next, CancellationToken ct)
    {
        if (!validators.Any())
            return await next();

        // One context per validator, not one shared between them. See below.
        ValidationResult[] results = await Task.WhenAll(
            validators.Select(v => v.ValidateAsync(new ValidationContext<TRequest>(request), ct)));

        ValidationFailure[] failures = [.. results.SelectMany(r => r.Errors).Where(f => f is not null)];

        if (failures.Length > 0)
            throw new ValidationException(failures);

        return await next();
    }
}
```

> **A `ValidationContext<T>` is not a value to share across validators.** It
> carries the failure list, and every `ValidationResult` built from it reports
> that whole list as its own — so two validators over one context each come back
> holding both failures, `SelectMany` counts each twice, and the caller is told
> its one empty field is two empty fields. `Task.WhenAll` runs the validators
> concurrently besides, which makes the shared list a race as well as a
> duplication. A context per validator costs an allocation per rule set and
> removes both. The duplication is invisible in the single-validator case every
> sample uses.

**The sequence is read twice — `Any()` and then `Select` — and that is not a
double resolution.** `Microsoft.Extensions.DependencyInjection` materialises an
`IEnumerable<T>` into an array while building the constructor's arguments, so
the validators exist before `HandleAsync` is entered and both reads walk the
same array. Materialising it again inside the method would buy nothing. This is
the same shape as the constraint note above — a library behaviour the code
leans on with nothing in the C# to say so — so it is pinned by a test,
`Enumerating_the_injected_validators_twice_constructs_them_once`, rather than
left to be re-argued in review.

Transaction — this is the behaviour that makes the domain-event and outbox
mechanism work, and it is the one worth reading closely.

It must not reference EF Core, because it lives in `Common.Application` and
§4.2 forbids it. The transaction boundary is therefore expressed as a port:

```csharp
namespace Common.Application;

/// <summary>
/// The command transaction boundary. Implemented in Infrastructure over the
/// service DbContext; Application never sees EF Core.
/// </summary>
public interface IUnitOfWork
{
    bool HasActiveTransaction { get; }

    /// <summary>
    /// Runs <paramref name="operation"/> inside one atomic unit, retrying the
    /// whole unit on transient faults. Persists aggregate changes, domain-event
    /// side effects and outbox rows together, or none of them.
    /// </summary>
    Task<TResult> ExecuteAsync<TResult>(Func<CancellationToken, Task<TResult>> operation, CancellationToken ct);

    Task<int> SaveChangesAsync(CancellationToken ct);
}
```

The behaviour depends only on that. It is
`Common.Application/TransactionBehavior.cs`, whole:

```csharp
namespace Common.Application;

public sealed class TransactionBehavior<TCommand, TResult>(
    IUnitOfWork unitOfWork,
    IDomainEventDispatcher domainEvents,
    IIdempotencyMarkerStore markers,
    IdempotencyContext idempotency)
    : IPipelineBehavior<TCommand, TResult>
    where TCommand : ICommand<TResult>
{
    public async Task<TResult> HandleAsync(TCommand command, NextDelegate<TResult> next, CancellationToken ct)
    {
        // Its handler dispatches the commands that open units, and a key belongs to one of those (§6.3).
        if (command is ISpansUnitsOfWork)
        {
            if (unitOfWork.HasActiveTransaction)
            {
                throw new InvariantViolationException(
                    $"{typeof(TCommand).Name} spans units of work and was dispatched inside one.");
            }

            if (idempotency.Key is not null)
            {
                throw new InvariantViolationException(
                    $"{typeof(TCommand).Name} spans units of work, so no unit here could commit its key.");
            }

            return await next();
        }

        // Already inside a transaction (nested dispatch) — do not open another.
        if (unitOfWork.HasActiveTransaction)
            return await next();

        // Read once, before the unit, so a nested dispatch that overwrites the context marks nothing here.
        string? key = idempotency.Key;

        return await unitOfWork.ExecuteAsync(
            async token =>
            {
                // Before the handler, so a duplicate whose commit landed costs a lookup (ADR-037).
                if (key is not null && await markers.ExistsAsync(key, token))
                    throw new CommandAlreadyCommittedException(key);

                TResult result = await next();

                // A rejected command stages nothing, saves nothing and writes no marker.
                if (result is Result { IsFailure: true })
                    return result;

                // Stages outbox rows only; reactions run after commit (§7.5).
                await domainEvents.DispatchAsync(token);

                // Principle 3 (§2.3), asserted at run time rather than by an architecture test (§6.3).
                if (unitOfWork.ModifiedAggregateCount > 1)
                {
                    throw new InvariantViolationException(
                        $"{typeof(TCommand).Name} modified {unitOfWork.ModifiedAggregateCount} " +
                        "aggregate roots. One transaction, one aggregate (§2.3 principle 3) — " +
                        "the second aggregate should react to a domain event after commit (§7.5).");
                }

                // After the count check, so a command about to be refused leaves no marker to refuse its retry.
                if (key is not null)
                    await markers.MarkAsync(key, token);

                await unitOfWork.SaveChangesAsync(token);

                return result;
            },
            ct);
    }
}
```

**This is the whole behaviour.** Nothing below adds to it. Every sample in this
document that shows part of a pipeline is an excerpt of something, and the one
place that matters is this one — because a behaviour assembled from fragments
loses whichever fragment the reader did not scroll to, and the missing piece is
silent in all three cases: no failure guard commits rejected commands, no
dispatch publishes nothing, no count check makes principle 3 advisory.

The failure guard is one pattern for every command shape, without reflection,
because `Result<T>` derives from `Result`; returning there skips the staging
and the save, so the transaction commits nothing and no outbox row announces a
state change that did not happen. The count check runs after dispatch, so the
outbox rows a legitimate single-root command stages are already in the tracker
and are not miscounted.

> **A rejected command must not have written anything, and one guard is not
> enough to promise that.** This one skips the staging and the save, which
> covers everything EF is tracking. It does nothing about a write that already
> reached the connection — `ExecuteRawAsync` (below) executes immediately, and
> no amount of not-calling-`SaveChanges` takes it back. That is why
> `EfUnitOfWork.ExecuteAsync` carries the *same* check before `CommitAsync`
> (§6.3): the two together mean a failed command commits nothing by either
> route.
>
> **Validate first, mutate second** remains the rule, because the guards make
> breaking it cost a discarded write rather than a committed lie — but a rule
> whose enforcement is two checks in two types is a rule worth testing, and
> both are tested: `TransactionBehaviorTests` asserts `SaveChanges` once on
> success and never on failure, and each service's
> `The_behaviour_leaves_no_row_when_a_handler_writes_raw_and_then_fails` that
> a handler that calls `ExecuteRawAsync` and then returns `Result.Failure`
> leaves no row behind.

> **The two marker calls are the only thing in this behaviour that belongs to
> another section, and where each one sits is the whole of what it buys.**
> [§8.5](08-caching-redis.md) owns the mechanism and
> [ADR-037](adr/ADR-037-the-idempotency-marker-is-a-row-in-the-commands-own-transaction.md)
> owns the decision; what this behaviour supplies is the one thing §8.5 has no
> access to — a transaction. A marker written anywhere else is a second Redis
> claim in different clothes, and §8.5's whole residual was that no ordering of
> two systems is atomic with a SQL commit.
>
> **The read is before `next()` and the write is after the guards, and neither
> is a matter of taste.** Reading first means a command that already committed
> does no work at all, rather than doing it and losing it to a constraint
> violation on the way out. `PlaceOrderPricing`, whose work comes before this
> behaviour, makes the same read first, and this one still decides. Writing
> after the failure guard and after the aggregate count means a command *this*
> transaction is about to refuse leaves no marker behind — otherwise a refused
> command would permanently refuse its own retry, which is the opposite of what
> the mechanism is for.
>
> **What this behaviour does not supply is the timestamp, and that is the one
> thing about the row it deliberately leaves to somebody else.** `MarkAsync`
> passes a key and nothing more: `CommittedAt` is written by a
> `SYSDATETIMEOFFSET()` column default, so the row is aged by the database it
> commits to rather than by whichever replica ran the command. §8.5 and
> [ADR-038](adr/ADR-038-the-marker-and-its-claim-are-ordered-by-construction-not-a-margin.md)
> carry the argument; what matters here is that this behaviour has no clock in
> it to get wrong.
>
> **The key is read once, before anything runs, and that is a guard rather than
> a style.** A command dispatched from inside a command handler runs its own
> `IdempotencyBehavior`, which overwrites the context while this transaction is
> still open; a behaviour re-reading it afterwards would mark the inner
> command's key against the outer command's rows. Nothing in this document
> dispatches a command from a command handler that runs inside a unit, and
> `No_command_handler_dispatches_a_command` asserts so per service — the
> capture is what keeps the day that gate fails a stopped build rather than a
> wrong row.
>
> **A command that must make a slow call between two commits says so with
> `ISpansUnitsOfWork`, and the behaviour then opens nothing for it.** Its
> handler dispatches the commands that each open a unit and makes the call
> between them, with no transaction held. It is the one handler the gate
> above lets take a dispatcher, because no outer transaction exists for an
> inner command to land in; it may carry no idempotency key, since no unit of
> its own could commit the marker, and the behaviour refuses one rather than
> drop it, as it refuses the command itself inside a unit already open. Its
> recovery is its own design: whatever a crash between the units leaves has
> to be finished by running the command again. A command whose handler
> only dispatches such a command carries the marker too, since the
> behaviour would refuse the inner one inside its unit, and makes no call
> of its own. So does a command that must act once the unit it dispatched
> has committed, as a business count must (§13.3); a crash may lose what it
> does then and no rerun finishes it, so it is a count and never a fact. So
> does a command over many aggregates, which dispatches one command for each:
> `ImportProductsCommand` and `ImportPricesCommand`, whose rerun passes over
> what is already applied
> ([ADR-362](adr/ADR-362-catalog-imports-products-and-prices-by-external-identifier-each-changed-record-in-its-own-transaction-2499.md)).
> The others in the reference domain are `StartPaymentCommand`, the
> `AuthorisePaymentCommand` and `AuthoriseSupplementCommand` that dispatch it
> for the bus, `EndPaymentAttemptCommand`, `ReconcilePaymentCommand` and
> `CapturePaymentCommand`
> ([ADR-235](adr/ADR-235-a-payment-intent-may-be-pending-on-its-customer-and-start-is-called-between-two-units-of-work-amending-adr-049-and-adr-218.md),
> [ADR-252](adr/ADR-252-payments-worker-asks-a-provider-about-unreported-payments-and-may-be-switched-off-amending-adr-104-adr-235-adr-241-and-adr-250.md),
> [ADR-253](adr/ADR-253-a-provider-may-be-asked-what-it-holds-under-a-start-key-amending-adr-234-adr-235-adr-241-adr-245-adr-246-and-adr-252.md),
> [ADR-261](adr/ADR-261-a-late-payment-is-checked-until-its-money-is-back-and-a-capture-is-counted.md),
> [ADR-372](adr/ADR-372-an-order-may-have-several-payments-each-supplement-keyed-by-a-sequence-and-answered-by-events-of-its-own-2491.md),
> [ADR-413](adr/ADR-413-an-orders-unpaid-payment-may-be-ended-and-attempted-again-at-a-new-amount.md)).

> **Nothing inside this transaction may make a network call to another
> service.** The behaviour wraps the whole handler, so any remote call a handler
> makes is held open across the wire. A single slow peer can pin a SQL Server
> transaction — and its pooled connection — for the whole of the hop's client
> total (§9.7's timeout hierarchy) per request. Under load that is
> connection-pool exhaustion and lock contention, and it converts "a peer is
> slow" into "this service is down", which is precisely what ADR-002 exists to
> prevent.
>
> A command handler may therefore read only its **own** database. Data owned by
> another service must already be present locally, projected from that service's
> events (§6.6). §9.7 states the general rule; this is where violating it hurts
> most, because the transaction makes the coupling invisible at the call site.
> An exception is a third party's call granted by its own record and made
> under a row lock that exists to serialise it; it stands only beside a bound
> on how many such transactions a replica holds against its pool. The one in
> the reference domain
> ([E.5.4](appendix-e-reference-domain.md#e54-the-synchronous-hops)) is the
> call [ADR-070](adr/ADR-070-payments-calls-its-provider-inside-its-consumers.md)
> grants, and
> [ADR-218](adr/ADR-218-a-provider-call-inside-the-lock-is-bounded-against-the-connection-pool-2211-amending-adr-049.md)
> is its bound. A call that can wait on a person is not one of these: it is
> made between two units, by the marker above. Nor is one whose answer the unit
> only reads: it is made before the unit opens, by a behaviour of the command's
> own, as the pipeline above places it.

### One aggregate per transaction

Principle 3 ([§2.3](02-architecture-at-a-glance.md)) says a transaction never spans two aggregates, and
nothing about `SaveChangesAsync` objects if a handler loads two — one save, one
commit, no complaint. The count in the behaviour above is what makes the rule
observable, and it needs two members on the port:

```csharp
public interface IUnitOfWork
{
    // ... as above

    /// <summary>Distinct aggregate roots with pending changes.</summary>
    int ModifiedAggregateCount { get; }

    /// <summary>
    /// Raw SQL on the transaction's own connection, for the rare table with no
    /// aggregate behind it (§9.6's OrderReviews). A command handler must not
    /// open its own connection — that write would commit outside this
    /// transaction.
    /// </summary>
    Task ExecuteRawAsync(string sql, object parameters, CancellationToken ct);
}
```

The EF implementation of both new members is in `EfUnitOfWork` below. Owned
children (`OrderLine`) do not count — they are part of their root, which is the
whole reason an aggregate is a consistency boundary rather than a table.

**Why a runtime check rather than an architecture test.** The violation is not
structural: nothing in a handler's *type* says how many aggregates it will
touch, and the second one is usually loaded conditionally, three calls deep.
An assertion at the transaction boundary catches it on the first execution that
does it — in a unit test, in CI, or on the developer's machine — with the
command name and the count in the message.

**When it fires, the fix is almost never to relax it.** A command that must
change two aggregates is describing a process, not a transaction: the second
aggregate reacts to the first one's domain event after commit (ADR-018), or the
two belong in one aggregate and the boundary is drawn in the wrong place. Both
are [§5.4](05-tactical-ddd.md) problems, and the exception says which sections to read.

Query handlers must never resolve `IUnitOfWork`. The behaviour is constrained to
`ICommand<TResult>` precisely so the read path cannot open a write transaction
or touch the outbox. `ChapterRules.QueryHandlers` ([§4.2](04-solution-structure.md))
refuses one whose constructor takes it, and never sees one that reaches it
through another service.

The EF Core implementation is one type for every service,
`Common.Infrastructure/Persistence/EfUnitOfWork.cs`, over the `DbContext` alias
[§9.5](09-messaging.md)'s inbox filter also takes, so the unit and the inbox
row share one context. Its `ExecuteAsync` is where the retry, the reset and the
commit decision meet:

```csharp
public async Task<TResult> ExecuteAsync<TResult>(
    Func<CancellationToken, Task<TResult>> operation,
    CancellationToken ct)
{
    IExecutionStrategy strategy = db.Database.CreateExecutionStrategy();

    return await strategy.ExecuteAsync(
        async token =>
        {
            db.ChangeTracker.Clear();

            await using IDbContextTransaction tx =
                await db.Database.BeginTransactionAsync(token);
            TResult result = await operation(token);

            if (result is Result { IsFailure: true })
            {
                db.ChangeTracker.Clear();

                return result;
            }

            await tx.CommitAsync(token);
            return result;
        },
        ct);
}
```

The strategy is called through its token-aware overload, so cancellation is
observed by the strategy itself; with the parameterless one the token reaches
only the calls inside the delegate, and a cancel during a retry backoff is not
seen until the delay elapses and the next attempt reaches one of them.

**The commit decision belongs with the commit.** §6.3's behaviour declines to
`SaveChanges` on a failed `Result`, but `ExecuteRawAsync` writes on this
transaction's connection immediately, and only a rollback undoes that.
Returning without committing disposes the transaction, which rolls it back. The
tracker is cleared on that path too, because a rollback that leaves the
rejected mutations tracked is only half a rollback: §9.5's inbox filter runs
after the consumer returns and saves unconditionally — it has its own row to
write — so anything a rejected handler left tracked would be persisted by it,
outside the transaction just rolled back. A domain refusal committing its own
mutations is the one outcome this boundary exists to prevent.

The two members the count and the raw write need:

```csharp
public int ModifiedAggregateCount => db.ChangeTracker
    .Entries()
    .Count(e => e.Entity is IAggregateRoot &&
        e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted);

public Task ExecuteRawAsync(string sql, object parameters, CancellationToken ct)
{
    IDbContextTransaction transaction = db.Database.CurrentTransaction ??
        throw new InvalidOperationException(
            "ExecuteRawAsync was called outside IUnitOfWork.ExecuteAsync. The write would commit " +
            "immediately on its own connection, outside the command's transaction (§6.3).");

    return db.Database.GetDbConnection().ExecuteAsync(
        new CommandDefinition(
            sql,
            parameters,
            transaction: transaction.GetDbTransaction(),
            cancellationToken: ct));
}
```

The raw write is handed the transaction's own connection and transaction,
explicitly, which is what makes it part of the command rather than beside it.
It is not `CurrentTransaction?.GetDbTransaction()`: a null-conditional there
hands Dapper `transaction: null`, and a command with no transaction
autocommits — so the one call this member exists to prevent would succeed
silently, on its own connection, outside the unit the caller believes it is
in. It is checked rather than trusted, for the reason the aggregate count is.

Two details worth keeping:

**`CreateExecutionStrategy` is not optional.** With SQL Server retry-on-failure
enabled, EF Core refuses to retry a user-initiated transaction unless the whole
unit is wrapped in the strategy. Omitting it produces an exception the first
time a transient network fault occurs in production. Note that the operation may
therefore run **more than once** — it must not have side effects outside the
transaction, which is another reason the outbox exists.

Outside the transaction is only half of it: **in-memory state survives a
rollback too**, because EF does not reset the change tracker when a transaction
fails. Without the `ChangeTracker.Clear()` above, attempt 2's load returns
attempt 1's tracked, already-mutated aggregate from the identity map rather
than the committed row, the domain method runs again, and one `SaveChanges`
commits the mutation twice — the staged outbox rows survive and double-publish
the same way. Clearing at the top of each attempt is the fix that keeps retry
behind the port; a fresh `DbContext` per attempt would move it into the
dispatcher and cost the behaviour above the property that it depends on nothing
but `IUnitOfWork`.

**`DbContext` never leaves Infrastructure.** An `IApplicationDbContext`
interface exposing `DbSet<T>` is a common shortcut and is explicitly rejected
here: it puts EF Core types in the Application signature, which defeats the
boundary while appearing to respect it. Aggregates are reached through
repositories; the transaction through `IUnitOfWork`; nothing else.

## 6.4 A command

Commands are imperative, named for the business intent, and immutable.
Here, in the reference domain, `PlaceOrderCommand`, its validator and its
handler are in `Ordering.Application/Orders/PlaceOrder/`
([E.4.3](appendix-e-reference-domain.md#e43-placeorder-and-where-its-prices-come-from)):

```csharp
namespace Ordering.Application.Orders.PlaceOrder;

// IIdempotentCommand is what puts this command through IdempotencyBehavior
// (§8.5). Carrying a CommandId is not enough — the behaviour is constrained on
// the interface, so a command with the field and not the interface is
// unprotected, and a retried POST creates a second order.
//
// There is no CustomerId here, and the omission is the control. The subject of
// a write is bound from the principal and never from the request (§11.4) — a
// field carrying it is one any authenticated caller sets to somebody else's
// GUID, creating an order attributed to them, shipped where the caller chose.
// A validator does not catch that: NotEmpty() is true of a stranger's subject.
public sealed record PlaceOrderCommand(
    Guid CommandId,
    IReadOnlyList<PlaceOrderItem> Items,
    AddressDto ShippingAddress,
    string Currency,
    string? Substitution = null,
    IReadOnlyList<string>? Codes = null,
    decimal? Tip = null,
    decimal? QuotedTotal = null,
    decimal? QuotedUpperBound = null,
    long? CartVersion = null,
    string? PaymentChannel = null) : ICommand<Result<Guid>>, IIdempotentCommand, IOrderContent
{
    // The key's operation segment, declared rather than read off the type name
    // (§8.5). Spelled in the domain's vocabulary so that copying the CLR name
    // back in reads as the mistake it is — a rename would otherwise change a
    // live key, and a rolling deployment serves both spellings at once.
    public static string OperationName => "ordering.order.place";
}

// A null location leaves the choice to Inventory (ADR-358).
public sealed record PlaceOrderItem(Guid ProductId, decimal Quantity, Guid? LocationId = null);
```

The validator's rules over the currency and the items, which
`PlaceOrderValidator` takes from `OrderContentValidator` beside its own for the
command id, the substitution policy, the cart version and the payment channel:

```csharp
RuleFor(x => x.Currency).NotEmpty().Matches(@"^[A-Za-z]{3}\z");
RuleFor(x => x.Items).NotEmpty();
this.RuleForList(
    x => x.Items,
    OrderLimits.MaxLines,
    $"An order cannot contain more than {OrderLimits.MaxLines} items.",
    each: items => items.ChildRules(item =>
    {
        item.RuleFor(i => i.ProductId).NotEmpty();
        item.RuleFor(i => i.LocationId).NotEqual(Guid.Empty);
        item
            .RuleFor(i => i.Quantity)
            .GreaterThan(0m)
            .LessThanOrEqualTo(OrderLimits.MaxQuantity);
    }),
    whole: () =>
    {
        RuleFor(x => x.Items)
            .Must(items => items.All(item => item is not null))
            .WithMessage("An order cannot contain a null item.");
        RuleFor(x => x.Items)
            .Must(items => items
                .GroupBy(i => i.ProductId)
                .All(product => product.Sum(i => i.Quantity) <= OrderLimits.MaxQuantity))
            .WithMessage($"An order cannot contain more than {OrderLimits.MaxQuantity} of one product.")
            .When(x => x.Items
                .All(i => i is not null && i.Quantity > 0 && i.Quantity <= OrderLimits.MaxQuantity));
        RuleFor(x => x.Items)
            .Must(items => items
                .GroupBy(i => i.ProductId)
                .All(product => product.Select(i => i.LocationId).Distinct().Count() == 1))
            .WithMessage("An order takes a product from one location.")
            .When(x => x.Items.All(i => i is not null));
    });
```

- **`NotEmpty` before `Matches`**, because `Matches` alone skips null, and a
  JSON `"currency": null` would reach the domain as a 500 rather than this 400.
  Letters, not just length — `Money.Of` refuses `"1$?"` as a bug; this refuses
  it as input (§5.7's division). `\z`, not `$`: .NET's `$` matches before a
  trailing newline, and `"EUR\n"` must fail here, not in the domain.
- **A maximum, and the bounds are `OrderLimits`'** rather than this
  validator's: `Web.Bff` quotes for the order this command places, so the two
  must refuse exactly the same baskets (ADR-045). The smallest quantity is the
  product's step, which only the price projection holds, so the pricer judges
  it and this rule asks only for a positive number
  ([ADR-311](adr/ADR-311-a-quantity-is-a-multiple-of-its-products-step-and-a-product-may-be-published-in-any-listed-unit-2485-amending-adr-045-and-adr-268.md)).
  The reader expands the
  product ids into one SQL parameter each and adds `@Currency` beside them;
  SQL Server's limit is 2100, so an unbounded list turns a well-formed request
  into a 500 rather than a 400.
- **A list is judged only within its cap.** `RuleForList`, in
  `Common.Application`, is the one way a validator runs a rule on each element:
  `each` holds the rules on an element and `whole` those that read every
  element, and both run only on a list that is present and no longer than the
  maximum. A cap in a rule beside a bare `RuleForEach` bounds nothing, because
  FluentValidation runs every rule: the list over it would still cost a failure
  per element. A test refuses a `RuleForEach` anywhere else. A list judged by
  one predicate alone needs no helper, but checks its cap before it reads an
  element.
- **`NotEmpty` stands beside it**, because `RuleForList` passes a missing list:
  whether a list may be missing is the validator's to say, and an explicit
  `"items": null` is then this one failure.
- **A null element has a rule of its own**, because `ChildRules` skips one and
  `OrderPricer` would dereference it for a 500 rather than this 400.
- **The quantity is bounded again over the merged lines**, because the
  per-item rule is not a bound on the order: a repeated product is legitimate
  and `Order.AddLine` merges the lines, so two items at the ceiling would place
  an order for twice it (ADR-045). It sums only items already in bounds,
  because a `decimal` sum past its range throws, and an item out of bounds
  does not stop this rule.
- **A repeated product names one location or none throughout**, because the
  merged line is filled from one place, and `Order.AddLine` refuses a second
  only as a fault
  ([ADR-358](adr/ADR-358-an-order-line-says-where-it-is-filled-from-and-an-addition-is-taken-from-one-of-those-places-2523.md)).

The quoted total and upper bound have no rule of their own: any figure below
the order's is refused by the handler. The content an order shares with
its quote, the items, the address, the currency, the codes and the tip, has its
rules in `OrderContentValidator`, as the quote's does. A cart version, where
one is sent, is above zero, and a payment channel has the shape of a channel's
name, whether or not one is configured under it. The handler, less its parse of the substitution
policy the validator has admitted and the merge of its items into the cart's
lines:

```csharp
public sealed class PlaceOrderHandler(
    IOrderRepository orders,
    PricedOrderContext pricing,
    IPricingStep step,
    IPersonalDataErasureRepository erasures,
    ICartRepository carts,
    ICurrentUser currentUser,
    IPriceHoldRules hold,
    TimeProvider clock)
    : ICommandHandler<PlaceOrderCommand, Result<Guid>>
{
    public async Task<Result<Guid>> HandleAsync(PlaceOrderCommand command, CancellationToken ct)
    {
        PricedOrder priced = pricing.Priced ?? throw new InvariantViolationException(
            $"{nameof(PlaceOrderCommand)} reached its handler unpriced; {nameof(PlaceOrderPricing)} prices it (§6.3).");

        // Read in the unit that inserts the order, so a holder can tell an order placed after an erasure from the
        // one the erasure was for (ADR-099), and under the lock (ADR-137), so an erasure is read here or erases it.
        await erasures.LockSubjectAsync(currentUser.Id, ct);

        // Read under the lock every change to a cart takes, so it cannot move before this unit commits (ADR-349).
        Cart? cart = command.CartVersion is null ? null : await carts.GetAsync(new CustomerId(currentUser.Id), ct);
        if (command.CartVersion is { } version && cart?.IsAt(version, Lines(command.Items)) != true)
            return Result.Failure<Guid>(OrderErrors.CartChanged(cart?.Version ?? 0, command.Items, cart?.Lines ?? []));

        DateTimeOffset placedAt = clock.GetUtcNow();
        IReadOnlyList<Guid> erasedUnder = await erasures.RequestsErasingAsync(currentUser.Id, placedAt, ct);

        Result<Order> placed = priced.Place(
            new CustomerId(currentUser.Id),
            command.ShippingAddress.ToDomain(),
            erasedUnder,
            placedAt,
            substitution,
            hold.Current,
            command.PaymentChannel);
        if (placed.IsFailure)
            return Result.Failure<Guid>(placed.Error);

        // Only a figure above what the customer was shown: a lower one is a price that fell since (ADR-345).
        Order order = placed.Value;
        if (command.QuotedTotal < order.Total.Amount || command.QuotedUpperBound < order.AuthorisationAmount.Amount)
            return Result.Failure<Guid>(OrderErrors.TotalChanged(order.Total, order.AuthorisationAmount));

        // In this unit, so an order is never placed on a reservation already given back (ADR-352).
        if (priced.ReservedFor is { } reserved && !await step.KeepAsync(reserved, ct))
            return Result.Failure<Guid>(OrderErrors.PricingUnavailable);

        orders.Add(order);
        cart?.Empty(placedAt);

        return Result.Success(order.Id.Value);
    }
}
```

The handler is thin by design. It loads what the domain needs, calls one domain
operation, and returns. The order's own rules — line merging, currency
consistency, minimum one line, a quantity within its unit's places — live in
`Order`. `OrderPricer`, which `PlaceOrderPricing` runs before the transaction
opens (§6.3), checks what the aggregate cannot see, and the quote runs it too,
then reads its figures off the same `Order` and adds none
([ADR-345](adr/ADR-345-ordering-quotes-an-order-with-the-code-that-places-it-and-refuses-one-that-costs-more-than-its-quote-2493.md)).
Each item's quantity is judged against its product's step, which is the
product's and comes with its price, on its own, so two halves of a piece merged
into a whole one are still refused, as `order.quantity_off_step`, a 422 for the
reason `order.products_unavailable` is one. Each product's line amount is then
judged: a priced one that rounds to nothing is
`order.quantity_below_minor_unit`, since it would be sold for nothing
([ADR-311](adr/ADR-311-a-quantity-is-a-multiple-of-its-products-step-and-a-product-may-be-published-in-any-listed-unit-2485-amending-adr-045-and-adr-268.md)).
The pricing step is asked last, for the charges beside the goods and for what is
taken off, and the customer's tip is added to what it answers. The built-in step
asks nobody. An external one is a third party behind a neutral protocol: where
it does not answer, the quote and the order both fail as
`order.pricing_unavailable`, a 503, and nothing is guessed
([ADR-347](adr/ADR-347-an-external-pricing-service-prices-an-order-over-a-neutral-protocol-before-its-transaction-opens-2493.md)).
The quote asks it for figures alone and the order asks it to reserve, so a code
that may be used once is spent by one order. The handler keeps the reservation
in the order's own transaction, and a worker commits or releases it by what
becomes of the order
([ADR-352](adr/ADR-352-a-pricing-service-holds-what-an-order-consumes-until-the-order-is-confirmed-or-cancelled-2494.md)).
`PricedOrder.Place` judges the order's amount to authorise, each line at its
upper bound beside the charges, against its ceiling
([ADR-315](adr/ADR-315-an-order-carries-the-amount-to-authorise-and-the-amount-held-beside-its-total-and-payments-holds-the-bound-2487-amending-adr-282.md)).
The tolerance travels with each item, since the bound is the aggregate's to
fix, and so do the product's name and the rate it is taxed at, which the line
keeps
([ADR-337](adr/ADR-337-an-order-line-keeps-the-tax-it-bears-at-a-rate-from-the-deployments-own-table-2492.md)).
If a handler grows past about forty lines, logic has usually leaked out of
the aggregate.

The cart is loaded and emptied beside the order, and the transaction's one
aggregate is still the order: `Cart` is no aggregate root, so that an order can
end the cart it was placed from in the unit that inserts it
([ADR-349](adr/ADR-349-the-cart-is-a-module-inside-ordering-priced-as-the-order-is-and-named-by-its-version-2501.md)).

`ICurrentUser` ([§11.4](11-identity-authorization.md)) is the only source of
the subject on this path. A command that reaches here is HTTP-borne — nothing
publishes `PlaceOrder` as a message — so the principal is always present, and
`Id` throwing on an unauthenticated call is the right failure rather than a
case to guard. The product ids are `Distinct`: two lines naming the same
product are a legitimate basket, and without it each repetition costs another
SQL parameter against the same 2100 ceiling `OrderLimits.MaxLines` is measured
against.

There is no metric in the handler. "Orders placed" is a count of orders that
committed, and the handler runs inside a transaction that may still roll back —
or be replayed whole by EF's retrying execution strategy (§6.3), which would
count the same order once per attempt. It is recorded by the projection instead
([§13.3](13-observability.md)).

Note the handler does not call `SaveChanges`. The transaction behaviour owns
that. And note `TimeProvider` — the .NET abstraction for the clock, which makes
`FakeTimeProvider` available in tests.

### Where the prices come from

`IProductPriceReader` is the one part of `OrderPricer` worth dwelling on,
because the obvious implementation is wrong.

Here, in the reference domain, prices are owned by **Catalog**
([E.4.3](appendix-e-reference-domain.md#e43-placeorder-and-where-its-prices-come-from)).
The tempting implementation calls Catalog over gRPC — and Ordering could then
place no order while Catalog is down. A handler that made the call itself would
also hold its transaction (§6.3) open across it.

Instead, in the reference domain, `IProductPriceReader` reads a **local
projection** in Ordering's own
database ([E.4.3](appendix-e-reference-domain.md#e43-placeorder-and-where-its-prices-come-from)), kept current by three of Catalog's product events —
`ProductPublished`, `PriceChanged` and `ProductDiscontinued` (§6.6). The third
is easy to leave off a list like this one and is what stops a withdrawn product
staying orderable. Two more, `ProductSuspended` and `ProductResumed`, keep a
mark of their own beside it, which no price clears (§6.6;
[ADR-291](adr/ADR-291-a-product-may-be-suspended-by-either-of-two-sides-and-ordering-keeps-a-mark-no-price-clears-2521.md)).
`ProjectedPriceReader`, in
`Ordering.Infrastructure/Persistence/ProjectedPriceReader.cs`, reads only the
rows still on sale, each with its product's name, the unit, step and tolerance
it was published with, and its tax category, which may have been named since
([ADR-340](adr/ADR-340-a-product-names-its-tax-category-once-and-each-line-taxed-at-the-default-is-counted-and-alerted-on-2492.md)):

```sql
SELECT
    p.ProductId,
    p.Amount,
    p.Currency,
    Unit = COALESCE(u.Unit, @Piece),
    QuantityStep = COALESCE(u.QuantityStep, 1),
    QuantityTolerance = COALESCE(u.QuantityTolerance, 0),
    n.Name,
    u.TaxCategory
FROM ordering.ProductPrices AS p
    LEFT JOIN ordering.ProductUnits AS u
        ON u.ProductId = p.ProductId
    LEFT JOIN ordering.Products AS n
        ON n.ProductId = p.ProductId
WHERE p.ProductId IN @ProductIds
    AND p.Currency = @Currency
    AND p.IsAvailable = 1
    AND NOT EXISTS (
        SELECT 1
        FROM ordering.ProductSuspensions AS s
        WHERE s.ProductId = p.ProductId
            AND s.IsSuspended = 1);
```

It binds the currency upper-cased, and the piece a product with no unit row
is:

```csharp
new
{
    ProductIds = productIds.Select(p => p.Value),
    Currency = currency.ToUpperInvariant(),
    Piece = UnitsOfMeasure.Piece
},
```

A product has no unit row when its `ProductPublished` has not arrived, when
the projection refused it (§6.6), or when it arrived before the table
existed, when every product was a piece
([ADR-268](adr/ADR-268-a-product-is-sold-in-a-unit-held-once-and-one-function-computes-a-line-2484-adding-to-adr-067.md)).
The join is outer for the last: an inner one would refuse every such
product until its owner republished it (§6.6). The cost is the first two,
each read as a piece once a price lists it.

Upper-cased because the **projection** upper-cases on write (§6.6) — not
because `Money.Of` does, which is true of the domain and not of the wire the
projection reads from. Comparing the caller's string as it arrived makes a
valid request depend on the server's collation.

Asking for no prices is a legal thing for a caller to do — the validator
refuses an empty `Items`, but this port is not only that caller's — so the
reader answers it without opening a connection, saving a round trip that can
only return nothing. That is an optimisation, not a repair: Dapper rewrites an
empty expansion to `IN (SELECT @Ids WHERE 1 = 0)`, which is valid and returns
no rows.

Three consequences, and the middle one is the point:

- **No network call to a peer.** The read is local, and a missing
  product is a domain rule rather than a timeout — `Error.Rule`, 422,
  `order.products_unavailable` (§10.5). Not a *validation* failure: the
  request was well-formed and the validator passed it, and §5.7 reserves that
  word for the 400 `ValidationBehavior` produces.
- **The owner of the prices can be down and orders still get placed**, which
  in the reference domain is Catalog
  ([E.4.3](appendix-e-reference-domain.md#e43-placeorder-and-where-its-prices-come-from)).
  Availability stops multiplying, which is the whole argument of §2.3
  principle 4 and ADR-002.
- **Prices can be stale by the projection's lag** — typically milliseconds.
  Where that is unacceptable, the order captures the price it used and payment
  reconciles against it; that is a business rule, not a reason to make the
  write path depend on another service being up.

§9.7's gRPC pricing client is a different caller: the **BFF**, reading prices to
render the order form before anything is submitted. A display read may be
synchronous and may fail with a spinner. The write path may not wait on another
of the platform's services. The one third party it may wait on is the pricing
service a deployment names, asked before the transaction opens (§6.3), and never
for what the goods cost.

**What a seller publishes, every buyer reads, so the validator holds it to
reading as it holds.** `PublishProductValidator` refuses a name with an
invisible or broken character
([ADR-085](adr/ADR-085-a-published-products-name-is-visible-text-and-its-thumbnail-is-https-from-a-host-the-seller-chooses.md)).
The request carries an image key and no URL, so the `https` rule is about the
configured base the service builds the stored URL from
([E.6.11](appendix-e-reference-domain.md#e611-the-product-image-upload),
[ADR-106](adr/ADR-106-an-s3-compatible-object-store-for-product-images-the-bff-issues-a-pre-signed-upload-url-472.md)).

## 6.5 A query

A query over stored state bypasses the domain model entirely. There is no
benefit to loading an aggregate, enforcing its invariants, and mapping it to a
DTO in order to display a list. A quote reads no stored order: it answers what
one would cost, so it builds the aggregate §6.4 would save and saves none
([ADR-345](adr/ADR-345-ordering-quotes-an-order-with-the-code-that-places-it-and-refuses-one-that-costs-more-than-its-quote-2493.md)).

Here, in the reference domain the query below is specified and not built, as
§6.6's callout says of its escalation; the queries Ordering does have are
[E.4.4](appendix-e-reference-domain.md#e44-the-queries-of-ordering-and-catalog)'s.
Its `Total` is the sum of each line's `LineAmount`
([ADR-268](adr/ADR-268-a-product-is-sold-in-a-unit-held-once-and-one-function-computes-a-line-2484-adding-to-adr-067.md))
and of the order's charges, less the discount each stores
([ADR-339](adr/ADR-339-an-order-has-charges-beside-its-lines-and-each-line-states-its-share-of-a-discount-2492.md)),
and plus the tax each stores where the order's prices exclude it
([ADR-337](adr/ADR-337-an-order-line-keeps-the-tax-it-bears-at-a-rate-from-the-deployments-own-table-2492.md)),
taken in the handler: a sum of price times quantity in SQL agrees with it only
while every quantity is whole, and a measured quantity
([ADR-311](adr/ADR-311-a-quantity-is-a-multiple-of-its-products-step-and-a-product-may-be-published-in-any-listed-unit-2485-amending-adr-045-and-adr-268.md))
makes it wrong at the last minor unit, which T-SQL's `ROUND`, not half to
even, does not mend.

```csharp
namespace Ordering.Application.Orders.GetOrderSummaries;

// Cursor and Limit are request-supplied; the customer is not, and that is the
// point of the omission. §11.4's subject rule applies to the read path exactly
// as it does to §6.4's write, and it matters more here: a subject a caller
// could name returns a page of somebody else's history rather than a single
// record. Customer IDs are GUIDs, but they appear in URLs, referrers, support
// tooling and prior responses — they are identifiers, not secrets.
public sealed record GetOrderSummariesQuery(string? Cursor, int Limit)
    : IQuery<CursorPage<OrderSummaryDto>>;

// Level 1. §6.6 rewrites this pair in place when the projection arrives —
// they are one slice at two points in its life, not two slices.
public sealed record OrderSummaryDto(
    Guid OrderId,
    string Status,
    decimal Total,
    string Currency,
    int LineCount,
    DateTimeOffset PlacedAt);

// One line of an order on the page, which the handler totals and counts.
internal sealed record OrderSummaryLine(
    Guid OrderId,
    string Status,
    string Currency,
    DateTimeOffset PlacedAt,
    decimal UnitPriceAmount,
    decimal Quantity,
    decimal DiscountAmount,
    decimal TaxAmount,
    bool PricesIncludeTax,
    decimal ChargesAmount,
    decimal ChargesDiscountAmount,
    decimal ChargesTaxAmount);

public sealed class GetOrderSummariesHandler(IDbConnectionFactory connections, ICurrentUser currentUser)
    : IQueryHandler<GetOrderSummariesQuery, CursorPage<OrderSummaryDto>>
{
    // The page's orders, then every line of each, since the subtotal
    // is LineAmount's sum and a sum in SQL does not reproduce it (ADR-268).
    private const string Orders =
        """
        WITH Page AS
        (
            SELECT TOP (@Take) o.Id, o.Status, o.Currency, o.PlacedAt, o.PricesIncludeTax
            FROM ordering.Orders o
            WHERE o.CustomerId = @CustomerId
        """;

    private const string Lines =
        """

            ORDER BY o.PlacedAt DESC, o.Id DESC
        )
        SELECT
            OrderId = p.Id,
            p.Status,
            p.Currency,
            p.PlacedAt,
            l.UnitPriceAmount,
            l.Quantity,
            l.DiscountAmount,
            l.TaxAmount,
            p.PricesIncludeTax,
            c.ChargesAmount,
            c.ChargesDiscountAmount,
            c.ChargesTaxAmount
        FROM Page p
        INNER JOIN ordering.OrderLines l
            ON l.OrderId = p.Id
        CROSS APPLY
        (
            SELECT
                ChargesAmount = COALESCE(SUM(oc.Amount), 0),
                ChargesDiscountAmount = COALESCE(SUM(oc.DiscountAmount), 0),
                ChargesTaxAmount = COALESCE(SUM(oc.TaxAmount), 0)
            FROM ordering.OrderCharges oc
            WHERE oc.OrderId = p.Id
        ) c
        ORDER BY p.PlacedAt DESC, p.Id DESC;
        """;

    // A cursor's page has a statement of its own: the keyset predicate
    // behind "@AfterPlacedAt IS NULL OR" cannot seek (ADR-179).
    private const string FirstSql = Orders + Lines;

    private const string AfterSql =
        Orders +
        """

                AND (o.PlacedAt < @AfterPlacedAt
                    OR (o.PlacedAt = @AfterPlacedAt AND o.Id < @AfterId))
        """ +
        Lines;

    public async Task<CursorPage<OrderSummaryDto>> HandleAsync(GetOrderSummariesQuery query, CancellationToken ct)
    {
        // A subject that is not a GUID has placed no order (§11.4).
        if (!currentUser.TryGetId(out Guid customerId))
            return new CursorPage<OrderSummaryDto>([], null);

        int limit = Math.Clamp(query.Limit, 1, 100);
        (DateTimeOffset PlacedAt, Guid Id)? after = Cursor.Decode(query.Cursor);
        using IDbConnection connection = connections.Create();

        // Fetch one extra order to determine whether a next page exists,
        // without a second COUNT(*) over the whole table.
        IEnumerable<OrderSummaryLine> lines = await connection.QueryAsync<OrderSummaryLine>(
            new CommandDefinition(
                after is null ? FirstSql : AfterSql,
                new
                {
                    // The one parameter that does not come from the query.
                    CustomerId = customerId,
                    Take = limit + 1,
                    AfterPlacedAt = after?.PlacedAt,
                    AfterId = after?.Id
                },
                cancellationToken: ct));

        // GroupBy keeps the statement's order, each order where its first
        // line is; every line is rounded at the currency's exponent first.
        List<OrderSummaryDto> rows =
        [
            .. lines.GroupBy(l => l.OrderId).Select(order =>
            {
                OrderSummaryLine first = order.First();
                // The one place the parts are added (ADR-337).
                var breakdown = new OrderBreakdown(
                    Money.Of(
                        order.Sum(l => LineAmount.Of(l.UnitPriceAmount, l.Quantity, first.Currency)),
                        first.Currency),
                    Money.Of(order.Sum(l => l.TaxAmount) + first.ChargesTaxAmount, first.Currency),
                    first.PricesIncludeTax,
                    Money.Of(order.Sum(l => l.DiscountAmount) + first.ChargesDiscountAmount, first.Currency),
                    Money.Of(first.ChargesAmount, first.Currency));
                return new OrderSummaryDto(
                    first.OrderId,
                    first.Status,
                    breakdown.Total().Amount,
                    first.Currency,
                    order.Count(),
                    first.PlacedAt);
            })
        ];

        bool hasMore = rows.Count > limit;
        List<OrderSummaryDto> items = hasMore ? rows.GetRange(0, limit) : rows;
        string? next = hasMore && items.Count > 0
            ? Cursor.Encode(items[^1].PlacedAt, items[^1].OrderId)
            : null;

        return new CursorPage<OrderSummaryDto>(items, next);
    }
}
```

> **The total is summed from its parts because the write model stores none.**
> `Order.Total` is derived, and `OrderConfiguration` ignores it
> ([§7.2](07-persistence.md)), so `ordering.Orders` has no
> `TotalAmount` column and selecting one is `Invalid column name`, not a slow
> query. The lines the page reads for `LineCount` and the order's charges are
> what supply it, which is the level-1 bargain in one line: every read
> re-derives what the write side chose not to keep.
>
> **A `TotalAmount` column does exist, one section down and on a different
> table.** §6.6's `OrderSummaries` stores it, written at projection time and
> again by each amendment, and that near-miss is why the rule is stated here
> rather than left to be inferred: the cheap-looking repair is to add the
> column to `ordering.Orders`, which contradicts §7.2 and gives the aggregate a
> second, storable total to disagree with its own.

> **Decision — cursor pagination is the default; `page`/`pageSize` is not.** See
> [ADR-016](adr/ADR-016-cursor-pagination-by-default.md). `OFFSET @n ROWS` requires SQL Server to produce and discard
> every skipped row, so page 500 costs roughly 500 times page 1. Worse, rows
> inserted while a user pages cause items to be skipped or repeated. A keyset
> cursor over `(PlacedAt DESC, Id DESC)` reads the same number of rows for every
> page and is stable under concurrent inserts. That holds only when a cursor's
> page has a statement of its own: written behind `@AfterPlacedAt IS NULL OR`,
> the keyset predicate is true of every row when the parameter is null, so it
> cannot be a seek, and page n reads every earlier page again
> ([ADR-179](adr/ADR-179-a-listing-orders-index-covers-its-page-and-a-cursors-page-has-its-own-statement-1626.md)).
> The cursor's statement must also seek to the cursor, which its plan shows:
> where the planner leaves `PlacedAt < @AfterPlacedAt OR (…)` residual after
> the customer, the bound is written as a predicate of its own,
> `PlacedAt <= @AfterPlacedAt AND (PlacedAt < @AfterPlacedAt OR Id < @AfterId)`,
> as §6.6's cursor page is. And it needs an index keyed in the cursor's whole
> order, which §6.6's projection carries and this level does not:
> the only index of `ordering.Orders` this query can use is on `CustomerId`
> ([§7.2](07-persistence.md)), so a page here seeks the customer and sorts their
> orders past the cursor.
> That is part of the level-1 bargain, bounded by one customer's history. The
> two differ because §6.6's table is built: its projection writes it, and
> [§7.4](07-persistence.md) has a read model take the chapter's shape, index
> plan included. A level-1 index would serve only this query, which is
> specified and not built, and §7.2 adds an index by the query that needs it.
>
> The cursor is **opaque** — base64 of the sort key plus the tiebreaker ID — so
> its layout stays an implementation detail rather than a public contract. Where
> a listing does make its sort public, the cursor also carries the query it was
> minted under
> ([ADR-073](adr/ADR-073-the-product-listing-takes-a-search-and-a-closed-sort-and-its-cursor-carries-both.md)).
> The tiebreaker is required: without it, rows sharing a `PlacedAt` value
> straddle the page boundary unpredictably.
>
> Offset pagination remains acceptable for a genuinely bounded admin list where
> jumping to an arbitrary page number is a real requirement. It is not the
> default.

Rules for the read side:

- **The subject is bound from the principal, never from the query.** A
  `CustomerId` on a query record or a query string is an IDOR with a page of
  results behind it; the rule and its two exceptions are stated once in
  [§11.4](11-identity-authorization.md).
- Dapper, not EF Core. No change tracking, no lazy loading, no accidental N+1.
- The query returns exactly the shape the caller needs. No generic DTO reused
  across six endpoints.
- Never `SELECT *`. Column lists are a contract.
- Pagination is mandatory on any collection endpoint whose size the **caller
  does not bound**, and cursor-based by
  default. There is no such thing as a small table in production.

  There are three exceptions, each narrow. One is a collection its own write
  bounds: the save that would pass the bound is refused, so the read is never
  larger than that bound, a page for a customer's addresses
  ([ADR-272](adr/ADR-272-a-customer-keeps-several-saved-addresses-each-with-its-delivery-details-2504-amending-adr-107.md)),
  `Category.MaxCategories` for the catalogue's category tree
  ([ADR-298](adr/ADR-298-the-catalogue-has-one-category-tree-the-operator-keeps-and-the-listing-narrows-to-a-category-and-prices-a-kilogram-2498.md))
  and `Location.MaxLocations` for Inventory's locations
  ([ADR-317](adr/ADR-317-a-location-is-data-inventory-keeps-a-person-creates-it-disabled-and-todays-stock-is-the-first-locations-2497.md)).
  A collection nobody saves, because the service derives it, is cut at the bound
  where it is written instead: what a customer buys regularly, at
  `RegularPurchaseProfiler.MaxProducts`
  ([ADR-353](adr/ADR-353-ordering-derives-what-a-customer-buys-regularly-from-their-own-orders-and-they-may-switch-it-off-2510.md)).
  The second has exactly one instance: a query the caller
  bounds by *enumerating* what it wants — in the reference domain, Catalog's
  `GetPrices`
  ([E.4.4](appendix-e-reference-domain.md#e44-the-queries-of-ordering-and-catalog)),
  which takes a list of product ids and returns at most one row each — none
  for an unknown,
  other-currency, withdrawn or draft id
  ([ADR-074](adr/ADR-074-a-seller-reads-their-own-products-and-withdraws-one-and-a-withdrawal-is-final.md),
  [ADR-292](adr/ADR-292-a-product-has-a-status-and-a-draft-is-in-no-public-read-no-price-quote-and-no-republish-2521-amending-adr-090-and-adr-179.md))
  — and is reached over the one
  synchronous hop [§9.7](09-messaging.md) permits. A cursor there would
  paginate a set the caller already holds. What such a query owes instead is
  a **ceiling on the list**, enforced by `GetPricesValidator.MaxProductIds`,
  because an unbounded `IN` list is the same unbounded read wearing a
  different hat. The third is an answer cut at the read's own
  ceiling, whose rest no caller pages to: Catalog's suggestions for a prefix,
  cut at `GetProductSuggestionsHandler.MaxLimit`
  ([ADR-312](adr/ADR-312-the-listing-names-the-query-it-corrected-and-suggests-names-for-a-prefix-2500.md)),
  and the priced search the assistant makes, cut at
  `SearchPricesHandler.MaxLimit`
  ([ADR-351](adr/ADR-351-the-assistant-proposes-a-cart-the-host-prices-it-and-only-the-customers-own-request-changes-one-2509.md)).
  A list its caller works through is cut the same way, since each row settled
  makes room for the next: the shared carts returned to a customer, at
  `GetReturnedCartsHandler.MaxReturned`
  ([ADR-355](adr/ADR-355-a-shared-cart-is-an-exchange-of-copies-behind-a-link-and-the-sender-settles-each-difference-2502.md)).
- `limit` is clamped server-side, to a ceiling each read owns. A client
  asking for 100000 rows gets that ceiling, not an error.
- Avoid `COUNT(*)` alongside a page. Fetching `limit + 1` rows answers "is there
  more?" without scanning the table. Return a total only where the UI genuinely
  displays one.
- Query handlers never mutate anything and never run inside the transaction
  behaviour.

**Here, in the reference domain, Catalog's one-product read returns the
listing's row and the product's text**
([E.4.4](appendix-e-reference-domain.md#e44-the-queries-of-ordering-and-catalog)).
`GET /v1/catalog/products/{id}` is `GetProductQuery`, and it answers with
`ProductPageDto`: the listing's members, then the description and the name
and description in every locale the product has one for, where a list shows
one name
([ADR-284](adr/ADR-284-productpublished-carries-what-subscribers-store-and-a-product-has-a-name-and-description-per-locale-2498-amending-adr-090.md)),
then its attributes, and the price per kilogram or litre the handler
computes on every read from the unit it is sold in and the net content
([ADR-295](adr/ADR-295-a-products-attributes-are-set-whole-by-its-seller-and-its-price-per-kilogram-or-litre-is-computed-on-every-read-2498.md)),
which the listing's row carries too, its category
([ADR-298](adr/ADR-298-the-catalogue-has-one-category-tree-the-operator-keeps-and-the-listing-narrows-to-a-category-and-prices-a-kilogram-2498.md)),
and its gallery's URLs in order
([ADR-300](adr/ADR-300-a-products-gallery-is-set-whole-and-in-order-each-upload-attached-as-the-thumbnail-is-2498.md)).
Its seller and its withdrawal are the seller's own reads'. The rule above
asks for the shape the caller needs, and the page needs more than the row,
so the detail record is its own type rather than the row widened for every
list. `QuantityAvailable` keeps the listing's meaning —
`null` is a level Inventory has never reported, not zero. An unknown id is
`ProductErrors.NotFound`, returned through `Result<T>` so the 404 carries its
`code` ([§10.5](10-api-gateway.md)), and so is a withdrawn product or a
draft: both reads hide one, and only its seller's own reads still show it
([ADR-074](adr/ADR-074-a-seller-reads-their-own-products-and-withdraws-one-and-a-withdrawal-is-final.md),
[ADR-292](adr/ADR-292-a-product-has-a-status-and-a-draft-is-in-no-public-read-no-price-quote-and-no-republish-2521-amending-adr-090-and-adr-179.md),
[ADR-283](adr/ADR-283-a-product-carries-an-external-systems-identifiers-and-a-bound-one-takes-no-hand-edit-2521-amending-adr-074-and-adr-090.md)).
It is cached, unlike the listing, because its row has invalidators for
everything it carries that can change, its text included since a seller may
set it after publication
([ADR-304](adr/ADR-304-a-products-text-is-set-whole-after-publication-and-a-change-of-a-name-raises-productrenamed-2498.md));
[§8.2](08-caching-redis.md) gives the rule and
[E.3.3](appendix-e-reference-domain.md#e33-8-caching) names them.

**Here, in the reference domain, Catalog's listing takes a search and a
closed sort, and its cursor carries both**
([ADR-073](adr/ADR-073-the-product-listing-takes-a-search-and-a-closed-sort-and-its-cursor-carries-both.md);
[E.4.4](appendix-e-reference-domain.md#e44-the-queries-of-ordering-and-catalog)).
`GetProductsQuery` adds `Q`, matched against the names of the listed
products by an index in each replica's memory that a typo, the other keyboard
layout and the other script do not defeat, and brought up to date by each
search ([ADR-306](adr/ADR-306-the-product-search-is-an-in-memory-index-in-each-catalog-replica-2500.md)),
which holds a bounded number of words a product and products a seller, and
none an operator suspended
([ADR-392](adr/ADR-392-a-product-gives-the-search-index-a-bounded-number-of-words-and-a-seller-lists-a-bounded-number-of-products-3009.md)),
and `Sort`, one of `ProductSort`'s values.
A sort key that is not one instant does not fit `Cursor.Encode`, so
`ProductCursor` lays out its own payload and makes it opaque through
`Cursor.Wrap`; it holds the ordering and the search beside the seek, and
`GetProductsValidator` refuses a cursor minted under another pair rather than
reading it as a position in this one. The cursor stays opaque, as the
decision above says. What it does not imply is a single ordering: without a
search there is one per sort, each with its keyset index, and none by price,
since each product keeps its own currency; a searched page is ordered and cut
in the index's memory, and its statement reads only that page's rows, however
many the search found
([ADR-309](adr/ADR-309-a-searched-listing-page-is-cut-in-the-search-indexs-memory-2637.md));
`Q` has no minimum, and what a common `Q` still costs the replica, the request
deadline and the gateway's anonymous budget bound
([ADR-220](adr/ADR-220-the-anonymous-product-searchs-whole-table-read-is-bounded-by-the-gateways-anonymous-rate-limit-2215-amending-adr-073.md)).
`Category` narrows the list to a category and every one under it, and the
cursor carries it too; a category's page with no search seeks a
`(CategoryId, …, Id)` index once per category under it and sorts what those
seeks return, and each row
carries the price per kilogram or litre the page computes
([ADR-298](adr/ADR-298-the-catalogue-has-one-category-tree-the-operator-keeps-and-the-listing-narrows-to-a-category-and-prices-a-kilogram-2498.md)).
The page is `ProductListPage`, which opens with `CursorPage<T>`'s two members
and names the query a searched page answered where it corrected `Q`, and
`GetProductSuggestionsQuery` suggests names for a prefix from the same index
([ADR-312](adr/ADR-312-the-listing-names-the-query-it-corrected-and-suggests-names-for-a-prefix-2500.md)).
`Locale` names each row in the caller's language where the product has a name
for it, after the page is cut, so it moves neither the order nor the cursor,
and a sort by name is by the product's own
([ADR-377](adr/ADR-377-the-product-listing-and-the-category-tree-are-named-in-the-locale-asked-for-2905.md)).

## 6.6 The progression — escalating to a physical split

Level 1 stops working when one of these becomes true, and not before:

- The read query needs data the write model does not store in a queryable shape.
- Read load contends with write load on the same tables.
- The query joins across so many tables that it cannot be made fast.
- Reads and writes need to scale independently.

Here, in the reference domain, **Ordering** is the service that escalates
([E.4.5](appendix-e-reference-domain.md#e45-the-ordering-escalation)). The
trigger is the customer order history screen: it needs images, and each
product's name as it is now, which live in Catalog and are in no write table
of Ordering's. An order line keeps only the name it was priced under
([ADR-337](adr/ADR-337-an-order-line-keeps-the-tax-it-bears-at-a-rate-from-the-deployments-own-table-2492.md)).
Joining across services is impossible; calling Catalog per row is an N+1 over
the network.

> **Here, in the reference domain the buyer's half of that screen is served
> from the BFF** ([E.4.5](appendix-e-reference-domain.md#e45-the-ordering-escalation)).
> [ADR-051](adr/ADR-051-the-buyers-order-read-is-a-projection-in-the-bff.md)
> puts the buyer's own order history in a projection `Web.Bff` owns, because
> that screen also needs payment and shipment facts Ordering does not hold. It
> meets this same trigger for this same reason one host out, with Catalog's
> stream feeding the names.
>
> **Here, in the reference domain the escalation below is Ordering's, and its
> lifecycle half is built**
> ([E.4.5](appendix-e-reference-domain.md#e45-the-ordering-escalation)).
> `OrderSummaryProjection` keeps `ordering.OrderSummaries` from the order's
> lifecycle events, records §13.3's counters of them, and gives
> Ordering's `projection.lag` its first writer. `ordering.Products` holds each
> product's name, which `ProductNameProjection` keeps for the packing reads
> ([ADR-333](adr/ADR-333-ordering-keeps-each-products-name-and-a-packer-searches-the-products-an-order-could-be-placed-for-2489.md))
> and for the order line, which copies it when it is priced.
> `ProductBarcodeProjection` keeps the barcodes the packer's search matches
> ([ADR-360](adr/ADR-360-the-packers-product-search-matches-a-barcode-whole-from-the-set-ordering-keeps-of-each-product-2523.md)).
> The thumbnail of `ordering.Products`, the handler below that writes one and
> the history query at either level, §6.5's and the escalated one below, are
> not built: the screen they serve is the BFF's. ADR-051 takes one screen, not
> the progression this section exists to demonstrate. The summaries' reader in
> `src/` is the staff order list
> ([ADR-274](adr/ADR-274-staff-list-orders-behind-a-permission-of-their-own-and-a-buyer-shows-only-under-a-second-2507.md)).

Here, in the reference domain
([E.4.5](appendix-e-reference-domain.md#e45-the-ordering-escalation)) the
upgrade adds denormalised tables inside Ordering's own database, kept
current by projections. Two of them serve the history query; three serve
`PlaceOrder` — the prices, `ordering.ProductSuspensions`, a mark the price
reader consults, and `ordering.ProductUnits`, which it joins, as it joins
`ordering.Products` for the name the line keeps — and a sixth,
`ordering.ProductWithdrawals`, is a watermark the upsert below consults and
nothing reads. The barcodes and their own watermark serve the packer's search
alone ([ADR-360](adr/ADR-360-the-packers-product-search-matches-a-barcode-whole-from-the-set-ordering-keeps-of-each-product-2523.md)). What
feeds each table and what reads it is [E.4.5](appendix-e-reference-domain.md#e45-the-ordering-escalation)'s
table; the shape the chapter argues from is a split in who reads. The tables for
the history screen are read by the escalated query below, which replaces
§6.5's, and the three for `PlaceOrder`, with the names, are read on the
**write** path (§6.4), and by the quote that prices as it does.
The packing reads
([E.6.16](appendix-e-reference-domain.md#e616-the-packing-workspace)) take the
names from the first and, for the product search, the other three beside them
and the barcodes, which nothing else reads.

Here, in the reference domain `ordering.ProductPrices` is the consequential one
([E.4.5](appendix-e-reference-domain.md#e45-the-ordering-escalation)). A read
model that only backs a screen can be stale with mild consequences; one that
backs a command handler is what keeps that handler from making a network call
inside a transaction.

```mermaid
graph LR
    subgraph Ordering
        CMD[Command handlers] --> WDB[(Write tables<br/>Orders, OrderLines, OrderCharges)]
        CMD --> OB[(Outbox)]
        OB -.->|local lane, after commit| PROJ[OrderSummaryProjection]
        PUB[[ProductPublished]] --> PROJ
        PUB --> PNP[ProductNameProjection]
        REN[[ProductRenamed]] --> PNP
        PUB --> PBP[ProductBarcodeProjection]
        IDC[[ProductIdentifiersChanged]] --> PBP
        PUB --> PP[ProductPriceProjection]
        CAT_EV[[PriceChanged<br/>ProductDiscontinued<br/>ProductSuspended<br/>ProductResumed]] --> PP
        PROJ --> RDB[(OrderSummaries)]
        PROJ --> PRD[(Products)]
        PNP --> PRD
        PBP --> BRC[(ProductBarcodes)]
        PP --> PDB[(ProductPrices)]
        PP --> PSD[(ProductSuspensions)]
        PP --> PUD[(ProductUnits)]
        RDB --> QRY[Query handlers]
        PRD --> QRY
        PDB --> QRY
        PSD --> QRY
        PUD --> QRY
        BRC --> QRY
        PUD --> PROJ
        PDB --> CMD
        PSD --> CMD
        PUD --> CMD
        PRD --> CMD
    end
```

Note the direction of the last four edges: `ProductPrices`, and the suspended
mark, the units and the names beside it, feed the **command** side. They are
the only read models in this design that an order depends on, which is why
§6.4 treats the prices' staleness as a business question rather than a display
one. A missing name refuses no order. Two other writes read a read model,
the same one: a customer's cart is filled from what they buy regularly
([ADR-353](adr/ADR-353-ordering-derives-what-a-customer-buys-regularly-from-their-own-orders-and-they-may-switch-it-off-2510.md)),
where a stale one adds a product they can take out again, and a customer is
reminded that something is running out
([ADR-364](adr/ADR-364-a-customer-who-asks-is-reminded-that-something-they-buy-regularly-is-running-out-the-first-notice-about-no-order-2510.md)),
which reads it under the customer's lock.

Here, in the reference domain
([E.4.5](appendix-e-reference-domain.md#e45-the-ordering-escalation)) the
summary table carries the order's own facts, and an id per line for the facts
that are Catalog's:

```sql
-- Only the three columns every event carries are NOT NULL. The rest arrive
-- with OrderPlaced, but for Revision and an amended total, which arrive with
-- OrderAmended, and PricedAttempt and a new price's, which arrive with
-- OrderRepriced, and §9.4 does not guarantee that OrderPlaced is claimed
-- first: a status event that beats it inserts a row identified only by id,
-- status and time. PlacedAt IS NULL is what marks such a row incomplete.
CREATE TABLE ordering.OrderSummaries
(
    OrderId           UNIQUEIDENTIFIER NOT NULL PRIMARY KEY,
    Status            VARCHAR(32)      NOT NULL,
    -- The latest instant of the order's placement and status changes, all on
    -- Ordering's OWN clock; an amendment of a row that exists leaves it.
    -- Catalog's stream does not touch this table; ordering.Products carries a
    -- watermark per product, which is what the callout after the projection
    -- says a second column here could never be.
    UpdatedAt         DATETIMEOFFSET   NOT NULL,

    CustomerId        UNIQUEIDENTIFIER NULL,
    TotalAmount       DECIMAL(19,4)    NULL,
    Currency          CHAR(3)          NULL,
    LineCount         INT              NULL,
    -- A JSON array of product ids, in the order the lines were placed, and
    -- nothing else. The image, and the name as it is now, are Catalog's
    -- facts about a PRODUCT rather than about this order, so they live once
    -- in ordering.Products and are resolved on read.
    Products          NVARCHAR(MAX)    NULL,
    PlacedAt          DATETIMEOFFSET   NULL,

    -- Set when the order reaches those states. ConfirmedAt is what makes
    -- fulfilment duration measurable from the row rather than from whichever
    -- handler happened to see both ends; CancelReason is the metric's tag, and
    -- is worth a column anyway — "why was my order cancelled" is a question the
    -- history screen should answer.
    ConfirmedAt       DATETIMEOFFSET   NULL,
    CancelReason      VARCHAR(32)      NULL,
    -- The last amendment's revision, NULL until one (ADR-319): the guard that
    -- keeps a stale revision, or a late placement, off TotalAmount.
    Revision          INT              NULL,
    -- The payment attempt the total is for, NULL until the unpaid order is
    -- priced again (ADR-420): the same guard, below any revision.
    PricedAttempt     INT              NULL,

    -- Counted-once flags (§13.3). A business counter is not idempotent, so the
    -- fact that it fired is state like any other.
    PlacedCounted     BIT NOT NULL CONSTRAINT DF_Summaries_Placed     DEFAULT 0,
    CancelledCounted  BIT NOT NULL CONSTRAINT DF_Summaries_Cancelled  DEFAULT 0,
    FulfilmentCounted BIT NOT NULL CONSTRAINT DF_Summaries_Fulfilment DEFAULT 0
);

CREATE INDEX IX_OrderSummaries_Customer_PlacedAt
    ON ordering.OrderSummaries (CustomerId, PlacedAt DESC, OrderId DESC)
    INCLUDE (Status, TotalAmount, Currency, LineCount);

-- The staff order list's one order, whole and by status (ADR-274).
CREATE INDEX IX_OrderSummaries_PlacedAt
    ON ordering.OrderSummaries (PlacedAt DESC, OrderId DESC);

CREATE INDEX IX_OrderSummaries_Status_PlacedAt
    ON ordering.OrderSummaries (Status, PlacedAt DESC, OrderId DESC);
```

Here, in the reference domain
([E.4.5](appendix-e-reference-domain.md#e45-the-ordering-escalation)) the names
and images that query needs are Catalog's, and they are facts about a product
rather than about an order — so they get a table keyed the way the fact is
keyed, on the same precedent as `ProductWithdrawals` below:

```sql
CREATE TABLE ordering.Products
(
    ProductId    UNIQUEIDENTIFIER NOT NULL PRIMARY KEY,
    Name         NVARCHAR(200)    NOT NULL,
    -- The name's own stamp, Catalog's clock and not Ordering's: a rename
    -- moves it as a publication does, and carries no thumbnail (ADR-333).
    NamedAt      DATETIMEOFFSET   NOT NULL,
    -- This and UpdatedAt are the history query's, and not built.
    -- Nullable because ProductPublished.ThumbnailUrl is: a product may
    -- genuinely have no image, and NOT NULL here would be a promise Catalog
    -- never made.
    ThumbnailUrl NVARCHAR(400)    NULL,
    -- The publication's stamp, NULL until one arrives — and one row per
    -- product, so this versions exactly one sequence. That is the property
    -- no column on OrderSummaries could have had.
    UpdatedAt    DATETIMEOFFSET   NULL
);

-- The packer's search reads its page in this order (ADR-333).
CREATE INDEX IX_Products_Name
    ON ordering.Products (Name, ProductId);
```

The price table is smaller and hotter — it is read on every `PlaceOrder`:

```sql
CREATE TABLE ordering.ProductPrices
(
    ProductId    UNIQUEIDENTIFIER NOT NULL,
    Currency     CHAR(3)          NOT NULL,
    Amount       DECIMAL(19,4)    NOT NULL,
    IsAvailable  BIT              NOT NULL DEFAULT 1,
    UpdatedAt    DATETIMEOFFSET   NOT NULL,
    CONSTRAINT PK_ProductPrices PRIMARY KEY (ProductId, Currency)
);

-- The withdrawal watermark, at product level because ProductDiscontinued
-- carries no currency (§9.1) and this table is keyed by one.
CREATE TABLE ordering.ProductWithdrawals
(
    ProductId    UNIQUEIDENTIFIER NOT NULL PRIMARY KEY,
    WithdrawnAt  DATETIMEOFFSET   NOT NULL
);

-- The suspended mark, at product level for the same reason, and moved by
-- ProductSuspended and ProductResumed alone (ADR-291).
CREATE TABLE ordering.ProductSuspensions
(
    ProductId    UNIQUEIDENTIFIER NOT NULL PRIMARY KEY,
    IsSuspended  BIT              NOT NULL,
    ChangedAt    DATETIMEOFFSET   NOT NULL
);

-- The unit, step and tolerance a product was published with, and its tax
-- category, at product level because a product has one of each in every
-- currency, and written by ProductPublished alone (ADR-311, ADR-340).
CREATE TABLE ordering.ProductUnits
(
    ProductId          UNIQUEIDENTIFIER NOT NULL PRIMARY KEY,
    Unit               NVARCHAR(3)      NOT NULL,
    QuantityStep       DECIMAL(19,3)    NOT NULL,
    QuantityTolerance  DECIMAL(5,4)     NOT NULL,
    TaxCategory        NVARCHAR(50)     NULL
);
```

`IsAvailable` rather than deleting on `ProductDiscontinued`: an order already
placed must still be explicable months later, and a row that vanishes takes its
price history with it.

> **A withdrawal has to survive having no row to write to.** The obvious
> discontinue is a single
> `UPDATE` over `ProductPrices`, and it reaches only the rows that exist when
> it runs. [§9.4](09-messaging.md) guarantees no ordering, so a withdrawal can
> be claimed ahead of a publish still retrying behind it: the `UPDATE` matches
> nothing, the publish then takes the upsert's `NOT MATCHED` branch — the one
> branch no `UpdatedAt` comparison can cover, because there is no target row to
> compare against — and a discontinued product is back on sale. A stale price
> for a currency the withdrawal never saw does the same with no reordering at
> all.
>
> **This section already makes the argument one projection up.**
> `OrderSummaries` uses a `MERGE` rather than an `UPDATE` for its status
> events precisely so a
> `Cancelled` claimed before its `OrderPlaced` does not "match no row, change
> nothing, and be marked processed". A status event can carry its own row into
> existence because it knows the key; a withdrawal cannot, because the key
> includes a currency it does not have. `ProductWithdrawals` is where it puts
> the fact instead, and the upsert consults it on exactly the branch that has
> nothing else to consult.
>
> **The tie rule only covers the pair that has a business answer, and Catalog
> is what keeps the other pair from arising.** Here, in the reference domain
> ([E.4.6](appendix-e-reference-domain.md#e46-the-price-projections-rebuild))
> a withdrawal and a price
> sharing a timestamp settle deterministically because there is a rule to
> appeal to — only a *later* price re-lists, so a tie is not later and the
> withdrawal wins. Two *prices* sharing one would be a different matter:
> nothing in the data would rank them, and whichever reached SQL first would
> win. The projection cannot answer that, because the order has to come from
> the publisher, and Catalog gives it: a product stamps each event after the
> one before it, and its row version serialises the writes, so one product's
> stamps follow the order they committed in, whichever replica's clock each
> read ([ADR-075](adr/ADR-075-a-products-events-are-stamped-in-the-order-its-writes-committed.md)).
> Two prices for one product then never share a stamp, and a tie the strict
> comparison does see is a redelivery, tying with itself; the record names
> the one window where the order does not yet hold, beside the previous
> release.
>
> A **watermark** rather than a flag, for the reason `UpdatedAt` is a
> comparison: delivery is unordered, so what the projection must refuse is a
> price *older* than the withdrawal, arriving after it.
> Here, in the reference domain
> ([E.4.6](appendix-e-reference-domain.md#e46-the-price-projections-rebuild))
> a newer one would still
> re-list the product, in currencies that have rows and in currencies that do
> not, and Catalog makes no price change after a withdrawal: one is final
> there, and a price change after it is refused at the source
> ([ADR-074](adr/ADR-074-a-seller-reads-their-own-products-and-withdraws-one-and-a-withdrawal-is-final.md)).
> "Newer" is the stamps' order, and the stamps follow the commits', so a price
> committed before a withdrawal is not stamped after it, even on a replica
> whose clock runs ahead — once every replica runs the release that orders
> them; ADR-075 names the window before that.
>
> **The upsert's read of that watermark needs its own `HOLDLOCK`, and taking
> it first is what stops the two statements deadlocking.** The answer that
> matters there is an *absence*, and at read committed nothing protects it past
> the read — under the read-committed snapshot every service database runs
> ([§7.1](07-persistence.md)) the read takes no lock at all — so a
> discontinuation can commit between the read and the insert, and the hole
> reopens one level down. `HOLDLOCK` on
> `ProductPrices` does not reach `ProductWithdrawals`; each table's lock is its
> own. The discontinue statement already takes the two in watermark-then-prices
> order, so the upsert takes them in that order as well, which is the whole of
> the deadlock argument.

Here, in the reference domain the projection is
`Ordering.Infrastructure/Projections/ProductPriceProjection.cs`
([E.4.5](appendix-e-reference-domain.md#e45-the-ordering-escalation)). It lives in
Infrastructure, not Application — raw SQL and a connection factory — so
`AddOrderingInfrastructure`'s scan (§6.2) registers it, and Application's scan
would not see it. It is public because that scan is public-only: an internal
handler is registered as nothing at all, silently, with the endpoint still
bound. `ProductPublished` and `PriceChanged` run one upsert:

```sql
SET XACT_ABORT ON;

DECLARE @Written TABLE (Previous decimal(19, 4) NULL, Amount decimal(19, 4) NOT NULL);

BEGIN TRANSACTION;

DECLARE @IsAvailable bit =
    CASE
        WHEN EXISTS (
            SELECT 1
            FROM ordering.ProductWithdrawals WITH (HOLDLOCK)
            WHERE ProductId = @ProductId
                AND WithdrawnAt >= @OccurredAt)
        THEN 0
        ELSE 1
    END;

MERGE ordering.ProductPrices WITH (HOLDLOCK) AS target
USING (SELECT ProductId = @ProductId, Currency = @Currency) AS source
    ON target.ProductId = source.ProductId
    AND target.Currency = source.Currency
WHEN NOT MATCHED THEN
    INSERT (ProductId, Currency, Amount, IsAvailable, UpdatedAt)
    VALUES (@ProductId, @Currency, @Amount, @IsAvailable, @OccurredAt)
WHEN MATCHED AND target.UpdatedAt < @OccurredAt THEN
    UPDATE SET Amount = @Amount, IsAvailable = @IsAvailable, UpdatedAt = @OccurredAt
OUTPUT deleted.Amount, inserted.Amount INTO @Written (Previous, Amount);

COMMIT;

SELECT AmountChanged = CAST(
    CASE
        WHEN EXISTS (SELECT 1 FROM @Written WHERE Previous <> Amount)
        THEN 1
        ELSE 0
    END AS bit);
```

The last statement says whether an amount already there changed, and
`PriceChanged`'s handler records the event's age where it did
([§13.3](13-observability.md#133-domain-metrics)).

`WITH (HOLDLOCK)` on the `MERGE` is not decoration. A bare `MERGE` takes no
range lock over the key it failed to find, so two deliveries for one
`(ProductId, Currency)` can both take the `NOT MATCHED` branch and the loser
violates the primary key. The endpoint (§9.8) sets no
`ConcurrentMessageLimit`, so deliveries can overlap and that is ordinary
rather than contrived — and its retry would absorb it, which is the argument
for closing it here: a correctness property repaired by a retry policy stops
holding the day somebody tunes the retry policy. The `MATCHED` branch is an
out-of-order guard, as `OrderSummaries`' ranked status is, so a retried stale
event cannot overwrite a newer price; it is strict where the withdrawal comparison is not,
and the callout above says why the two ties break differently.

`ProductDiscontinued` runs the other statement:

```sql
SET XACT_ABORT ON;
BEGIN TRANSACTION;

MERGE ordering.ProductWithdrawals WITH (HOLDLOCK) AS target
USING (SELECT ProductId = @ProductId) AS source
    ON target.ProductId = source.ProductId
WHEN NOT MATCHED THEN
    INSERT (ProductId, WithdrawnAt)
    VALUES (@ProductId, @OccurredAt)
WHEN MATCHED AND target.WithdrawnAt < @OccurredAt THEN
    UPDATE SET WithdrawnAt = @OccurredAt;

UPDATE ordering.ProductPrices
SET IsAvailable = 0, UpdatedAt = @OccurredAt
WHERE ProductId = @ProductId
    AND UpdatedAt <= @OccurredAt;

COMMIT;
```

The watermark goes first, because it is the half that must survive having no
price row to write to, and it is monotonic: a stale withdrawal must not move
it back over a later one. The `UPDATE` then reaches the rows that already
exist, and the watermark covers the ones that do not, so between them every
currency is reached. The two are one transaction because they are one fact:
the watermark alone leaves existing prices orderable, the rows alone leave the
hole. Redelivery repairs either, a message that exhausts §9.8's retries does
not, and `XACT_ABORT` is what rolls the first statement back when the second
fails.

Here, in the reference domain
([ADR-291](adr/ADR-291-a-product-may-be-suspended-by-either-of-two-sides-and-ordering-keeps-a-mark-no-price-clears-2521.md))
a suspension is a third fact about a product, and unlike a withdrawal it is
lifted: `ProductSuspended` and `ProductResumed` each run one `MERGE` into
`ordering.ProductSuspensions`, under the same `HOLDLOCK` and the same strict
`ChangedAt < @OccurredAt` guard as the price upsert, so the newest of the two
wins whichever arrives first. Neither statement touches `ProductPrices`, and
no price touches the mark: a price for a suspended product is stored and
does not make it orderable, where a later price does re-list a withdrawn
one. The record says why the source's prices must not lift a person's
suspension.

Here, in the reference domain
([E.4.5](appendix-e-reference-domain.md#e45-the-ordering-escalation),
[ADR-311](adr/ADR-311-a-quantity-is-a-multiple-of-its-products-step-and-a-product-may-be-published-in-any-listed-unit-2485-amending-adr-045-and-adr-268.md))
a product's unit, step and tolerance are a fourth fact, and the simplest:
they are fixed at publication, so `ProductPublished` inserts its row into
`ordering.ProductUnits` before the price upsert runs and never updates them,
and every copy of the event carries the same three. An absent member is
[ADR-268](adr/ADR-268-a-product-is-sold-in-a-unit-held-once-and-one-function-computes-a-line-2484-adding-to-adr-067.md)'s
default. The handler refuses a unit `UnitsOfMeasure` does not list, a step
that is not positive or is finer than the unit, and a tolerance outside zero
to one, writing nothing: an order judges its quantities by them, so a bad one
would refuse every order for the product, and an unlisted unit means Catalog
was released before this host.

The same row holds the product's tax category, the one value a later copy of
the event may fill, wherever an earlier one was published without it. A
category no table could name is kept as none and does not refuse the event,
because an order is taxed at the deployment's default then
([ADR-337](adr/ADR-337-an-order-line-keeps-the-tax-it-bears-at-a-rate-from-the-deployments-own-table-2492.md)).
A category named after publication arrives as that later copy, stamped as the
product's next event
([ADR-340](adr/ADR-340-a-product-names-its-tax-category-once-and-each-line-taxed-at-the-default-is-counted-and-alerted-on-2492.md)).

The currency is upper-cased in the projection, and in the reader (§6.4) as
well. Nothing between the publisher's `Money` and this statement normalises
anything: `Currency` crosses the wire as a string like any other, so what
arrives is whatever the publisher put in the contract. Under a case-sensitive
collation an unnormalised one writes a row the reader cannot find, and a
second primary-key row beside the one it can — so both sides normalise, and
neither call is redundant.

`ProjectedPriceReader` (§6.4) filters on `IsAvailable = 1` and leaves out a
suspended product, so a discontinued or suspended product produces the same
`ProductsUnavailable` failure as one this service holds no price for at all —
which is what the customer experiences either way.
Note which condition that is: **not** a product whose `ProductPublished` never
arrived, since `PriceChanged` reaches the same insert branch and lists it.

> **A projection with no publisher is worse than a remote call.** If this
> service has applied neither of the two events that write a price row — and
> here, in the reference domain
> ([E.4.6](appendix-e-reference-domain.md#e46-the-price-projections-rebuild))
> the `ProductPublished` Catalog necessarily emitted when it published the
> product, a draft being announced to nobody
> ([ADR-292](adr/ADR-292-a-product-has-a-status-and-a-draft-is-in-no-public-read-no-price-quote-and-no-republish-2521-amending-adr-090-and-adr-179.md)),
> nor any later `PriceChanged`, which is optional — this table has no row for
> the product and every order containing it fails, silently, with a 422
> `order.products_unavailable` and no error in any log.
> Silently is the word that matters: a rule rejection is a *correct* answer from
> a service with no prices, so nothing about it looks like a fault. Two
> mitigations, both worth having: Catalog republishing its full catalogue on
> demand (an operational run of its migrator image, not a code path;
> [ADR-090](adr/ADR-090-catalog-republishes-the-facts-it-still-holds-from-the-migrator-image-with-their-original-stamps.md)), and the [§13.6](13-observability.md) alert on business volume, which catches the
> case where orders stop for a reason no technical metric shows.

> **Here, in the reference domain this projection's rebuild procedure is
> Catalog's republish** ([E.4.6](appendix-e-reference-domain.md#e46-the-price-projections-rebuild);
> [ADR-090](adr/ADR-090-catalog-republishes-the-facts-it-still-holds-from-the-migrator-image-with-their-original-stamps.md)),
> for `ordering.Products` and `ordering.ProductBarcodes` as for
> `ordering.ProductPrices`.
> The trap at the end of this chapter says to keep a rebuild script in source
> control from day one, and Ordering cannot hold one: it has no source of truth
> for a price, a name or a barcode to rebuild *from*. Each is guarded on
> `OccurredAt`, so the constraint below binds them all equally.
>
> Here, in the reference domain everything published before
> `ordering-catalog-events` was first declared is simply absent — the broker
> drops what no queue is bound for — so a product Catalog listed last year is
> unorderable until Catalog speaks about it again
> ([E.4.6](appendix-e-reference-domain.md#e46-the-price-projections-rebuild)).
> That is the same silence the callout above describes, with a cause nobody can
> see from Ordering.
>
> **A republish is not the only thing that ends it.** `PriceChanged` runs the
> same upsert and inserts on the same `NOT MATCHED` branch, so an ordinary
> price change lists that product with no rebuild having happened — carrying a
> price and nothing else, because `PriceChanged` has no `Name` or
> `ThumbnailUrl` to carry. That is a door rather than a repair, and
> [ADR-027](adr/ADR-027-the-order-summary-stores-product-ids-and-resolves-the-name-locally.md)
> turns on it: an order placed through this door is the one a repair that read
> names at *insert* time could never fill, because at insert there is no name
> to read. A product whose price never changes stays absent indefinitely,
> which is why a republish is the procedure that repairs it.
>
> **The republish carries each product's original `OccurredAt`, and this is
> the part that is easy to get wrong.** A loop that re-emits `ProductPublished`
> stamped `now` would sail past every guard the projection has: the withdrawal
> watermark compares against the event's own timestamp, so a fresh one re-lists
> every product Catalog has ever discontinued (in the reference domain,
> [E.4.6](appendix-e-reference-domain.md#e46-the-price-projections-rebuild)).
> Rebuilding a read model is
> therefore not "replay the current state" but "replay the facts with the times
> they happened", which means Catalog has to have kept them: it has, each as a
> column of the product's row ([ADR-075](adr/ADR-075-a-products-events-are-stamped-in-the-order-its-writes-committed.md),
> [ADR-090](adr/ADR-090-catalog-republishes-the-facts-it-still-holds-from-the-migrator-image-with-their-original-stamps.md)),
> and the run stages each product's current state under those stamps. The price
> a product held between its first and last change is kept nowhere, and is not
> replayed.

A service's read models react to two different sources through two different
interfaces (§9.4): in the reference domain
([E.4.5](appendix-e-reference-domain.md#e45-the-ordering-escalation)),
Ordering's `OrderSummaryProjection` implements `IProjectionHandler<T>` for this
service's own events, arriving after commit through the local outbox lane, and
`ProductPriceProjection` implements `IIntegrationEventHandler<T>` for Catalog's
events, arriving from the broker.

Both run **after** the originating transaction has committed, on their own
connection. That is deliberate — a projection must never run inside the write
transaction ([§7.5](07-persistence.md)), because it would deadlock against the locks that
transaction still holds and would turn a read-model bug into a write-path
failure. The cost is a few milliseconds of lag; the benefit is that a broken
projection can be fixed and replayed without touching the write path.

Both must therefore be idempotent. The lifecycle half, in the reference domain,
is `Ordering.Infrastructure/Projections/OrderSummaryProjection.cs`
([E.4.5](appendix-e-reference-domain.md#e45-the-ordering-escalation)). It handles
every lifecycle event, not just the first: a projection that handles only
creation shows a status frozen at whatever the aggregate was when it was
born — and the SQL still looks correct, because the `UPDATE` branch exists and
simply never fires. `OrderStockConfirmed` is handled here but deliberately
absent from §9.3's publish allow-list: `AwaitingPayment` is a state
Ordering's own reads show and no other service has any business knowing.

The placement is one `MERGE`. Its source reads the order, so an order already
erased does not bring its buyer back, and holds that row until the insert
commits, so an erasure not yet at it finds the summary
([ADR-099](adr/ADR-099-an-order-carries-the-erasure-requests-its-customer-was-already-under-when-it-was-placed.md),
[ADR-137](adr/ADR-137-a-placement-and-an-erasure-for-one-customer-take-one-application-lock-and-run-one-after-the-other-1191-amending-adr-099.md)):

```sql
MERGE ordering.OrderSummaries WITH (HOLDLOCK) AS target
USING (
    SELECT OrderId = @OrderId,
        CustomerId = CASE
            WHEN (SELECT CustomerId FROM ordering.Orders WITH (REPEATABLEREAD) WHERE Id = @OrderId) = @Erased
            THEN NULL
            ELSE @CustomerId
        END) AS source
    ON target.OrderId = source.OrderId
WHEN NOT MATCHED THEN
    INSERT (OrderId, CustomerId, Status, TotalAmount, Currency, LineCount, Products, PlacedAt, UpdatedAt)
    VALUES (@OrderId, source.CustomerId, @Status, @Total, @Currency, @LineCount, @Products, @OccurredAt, @OccurredAt)
-- PlacedAt IS NULL fires once: a redelivery finds it set and writes nothing.
WHEN MATCHED AND target.PlacedAt IS NULL THEN
    UPDATE SET
        CustomerId  = source.CustomerId,
        TotalAmount = CASE
            WHEN target.Revision IS NULL AND target.PricedAttempt IS NULL THEN @Total
            ELSE target.TotalAmount
        END,
        Currency    = @Currency,
        LineCount   = @LineCount,
        Products    = @Products,
        PlacedAt    = @OccurredAt,
        UpdatedAt   = CASE WHEN target.UpdatedAt < @OccurredAt THEN @OccurredAt ELSE target.UpdatedAt END;
```

`@OccurredAt` is the event's own time, from the domain event the handler
receives, and stamps both the placement and the row's last change.

The matched branch is guarded by `PlacedAt IS NULL`, not by `UpdatedAt`: the
row exists because a status event, an amendment or a new price arrived first, and the
descriptive columns have never been written. Matching on that condition fires
exactly once — a redelivery finds `PlacedAt` set and does nothing, which is
what keeps the counter below honest. The descriptive facts describe the order
as it was placed, so a product an amendment adds
([ADR-334](adr/ADR-334-a-packer-replaces-or-adds-a-product-where-the-customer-allowed-it-at-checkout-2490-amending-adr-319-and-adr-330.md))
moves neither `LineCount` nor `Products`. They are immutable and always safe
to write, but for the total, which yields to a revision an amendment already
wrote
([ADR-319](adr/ADR-319-a-confirmed-order-is-amended-to-what-was-packed-within-its-bounds-and-the-amount-held-2488.md))
and to a new price
([ADR-420](adr/ADR-420-an-unpaid-orders-held-price-is-compared-and-a-higher-one-is-its-customers-to-accept-3193.md));
`Status` is not written at all, because something later already set it.
`Products` is written as a bare `Guid` array of the lines' product ids, and only
ids: what the screen shows beside each one is the
product owner's fact about the product, resolved on read from
`ordering.Products`, so nothing is left blank for a later event to fill
([ADR-027](adr/ADR-027-the-order-summary-stores-product-ids-and-resolves-the-name-locally.md)).
With no member names on the wire there is nothing for the two sides to
disagree about.

The status transitions share one statement, because they differ only in the
value written — and because a per-event copy is how one of them ends up
missing the out-of-order guard:

```sql
MERGE ordering.OrderSummaries WITH (HOLDLOCK) AS target
USING (SELECT OrderId = @OrderId) AS source
    ON target.OrderId = source.OrderId
WHEN NOT MATCHED THEN
    INSERT (OrderId, Status, UpdatedAt, ConfirmedAt, CancelReason)
    VALUES (@OrderId, @Status, @OccurredAt, @ConfirmedAt, @CancelReason)
WHEN MATCHED THEN
    UPDATE SET
        Status       = CASE WHEN target.Status IN @Earlier THEN @Status ELSE target.Status END,
        UpdatedAt    = CASE WHEN target.UpdatedAt < @OccurredAt THEN @OccurredAt ELSE target.UpdatedAt END,
        ConfirmedAt  = COALESCE(target.ConfirmedAt, @ConfirmedAt),
        CancelReason = COALESCE(target.CancelReason, @CancelReason);
```

An `UPDATE` here would be the whole defect: §9.4 claims ordering is not
required, and a `Cancelled` claimed before its `OrderPlaced` would match no
row, change nothing, and be marked processed. The order would read
`AwaitingStock` for ever, with no error anywhere. The status guard is per
column, not on the branch: a redelivered `Confirmed` must not undo a `Shipped`
that followed, but it must still write `ConfirmedAt`. Guarded on the branch, a
`Confirmed` claimed after its `Shipped` would change nothing, and the
fulfilment claim below would never fire for that order. `ConfirmedAt` and
`CancelReason` each happen once, so the first value written stands. `@Earlier`
is every status before `@Status` in the lifecycle, in `OrderStatus`'s own
order, and not a comparison of instants: `@OccurredAt` is the clock of
whichever replica wrote the event, and two replicas' clocks may differ by more
than two transitions do. It also settles the pairs that share one unit of work
and one instant: a confirmation that packs the order, with the packing step
off, and a despatch that packs a `Confirmed` one
([ADR-314](adr/ADR-314-an-order-is-packed-before-it-is-shipped-shipping-creates-its-shipment-on-orderpacked-and-the-packing-step-is-off-by-default-2486.md)).
The cancellation's reason is its wire code, not the enum: a metric tag is a
string either way, and `ToString()` on an enum makes its member names the
dimension values — renaming a member would silently split the series in two
(§13.3).

An amendment replaces the total, and only a later revision replaces it again
([ADR-319](adr/ADR-319-a-confirmed-order-is-amended-to-what-was-packed-within-its-bounds-and-the-amount-held-2488.md)). One that outruns its placement inserts the row as the
confirmation before it would, `Confirmed` at its own instant, and the
placement then fills every column but the total:

```sql
MERGE ordering.OrderSummaries WITH (HOLDLOCK) AS target
USING (SELECT OrderId = @OrderId) AS source
    ON target.OrderId = source.OrderId
WHEN NOT MATCHED THEN
    INSERT (OrderId, Status, UpdatedAt, TotalAmount, Revision)
    VALUES (@OrderId, @Status, @OccurredAt, @Total, @Revision)
WHEN MATCHED AND (target.Revision IS NULL OR target.Revision < @Revision) THEN
    UPDATE SET
        TotalAmount = @Total,
        Revision    = @Revision;
```

The guard is on the branch, unlike the status's: an amendment writes nothing
but the total and its revision, so a stale one has nothing else to record.

An unpaid order's new price replaces the total too, ranked by the payment
attempt it is for ([ADR-420](adr/ADR-420-an-unpaid-orders-held-price-is-compared-and-a-higher-one-is-its-customers-to-accept-3193.md)).
Only a paid order is amended and nothing re-prices one that is paid, so an
amendment's total stands whichever of the two arrives first:

```sql
MERGE ordering.OrderSummaries WITH (HOLDLOCK) AS target
USING (SELECT OrderId = @OrderId) AS source
    ON target.OrderId = source.OrderId
WHEN NOT MATCHED THEN
    INSERT (OrderId, Status, UpdatedAt, TotalAmount, PricedAttempt)
    VALUES (@OrderId, @Status, @OccurredAt, @Total, @Attempt)
WHEN MATCHED AND (target.PricedAttempt IS NULL OR target.PricedAttempt < @Attempt) THEN
    UPDATE SET
        TotalAmount   = CASE WHEN target.Revision IS NULL THEN @Total ELSE target.TotalAmount END,
        PricedAttempt = @Attempt;
```

Every write then calls `RecordPendingFactsAsync`, which records every business
fact the row now supports and has not yet been counted for — after each write,
because any write can be the one that completes a pair. The placement does not
count on rows affected: its row may have been created by a status event that
outran its `OrderPlaced`, in which case a cancellation is already sitting on
it uncounted — and an `OrderConfirmed` may be too. One call records whatever is
now true. For the same reason the status write returns nothing: handing the
next reader an `applied` on a status write is an invitation to write
`if (applied > 0)`, which is the bug, not the fix.

Each fact is an atomic claim: the flag flips and the values come back in one
`UPDATE`, so two dispatcher replicas racing the same order record it once.
This is the outbox's lease idiom (§9.4) applied to a counter — a metric is not
idempotent, so "it already fired" is state:

```sql
UPDATE ordering.OrderSummaries
SET PlacedCounted = 1
OUTPUT inserted.TotalAmount, inserted.Currency
WHERE OrderId = @OrderId
    AND PlacedAt IS NOT NULL
    AND PlacedCounted = 0;

UPDATE ordering.OrderSummaries
SET CancelledCounted = 1
OUTPUT inserted.CancelReason
WHERE OrderId = @OrderId
    AND PlacedCounted = 1
    AND CancelReason IS NOT NULL
    AND CancelledCounted = 0;

UPDATE ordering.OrderSummaries
SET FulfilmentCounted = 1
OUTPUT inserted.PlacedAt, inserted.ConfirmedAt
WHERE OrderId = @OrderId
    AND PlacedAt IS NOT NULL
    AND ConfirmedAt IS NOT NULL
    AND FulfilmentCounted = 0;
```

The placement's batch opens with one read more, before its transaction so that
it does not lengthen the time the write's locks are held: what each taxed
line's product says of itself. A line whose category is not its product's own
was taxed at the deployment's default, and the placement counts those lines
once its claim is won
([§13.3](13-observability.md#133-domain-metrics),
[ADR-340](adr/ADR-340-a-product-names-its-tax-category-once-and-each-line-taxed-at-the-default-is-counted-and-alerted-on-2492.md)):

```sql
SELECT ProductId, TaxCategory
FROM ordering.ProductUnits
WHERE ProductId IN @Taxed;
```

`PlacedAt` is the first claim's predicate, but `TotalAmount` and `Currency`
are what come back — non-null only because the placement `MERGE` writes all
three in one statement, or an amendment or a new price that outran it wrote
the total first, which the placement then counts at that total
([ADR-319](adr/ADR-319-a-confirmed-order-is-amended-to-what-was-packed-within-its-bounds-and-the-amount-held-2488.md)). They stay in one statement: a split that set
`PlacedAt` earlier would hand the claim a NULL decimal, and `PlacedFact`'s
non-nullable `TotalAmount` has nowhere to put it. The cancellation claim takes
`PlacedCounted = 1` in its predicate, not merely `PlacedAt IS NOT NULL`: a
cancellation must never be counted before the placement it belongs to.
Delivery order is not guaranteed on the lane (§9.4), and `cancelled` exceeding
`placed` is a state the write model cannot reach — a reconciliation that finds
it should be finding a real defect. The total the row holds, the later one
where an amendment or a new price outran the placement, reaches the metric through
`Money.Of`, not `new Money`, because the constructor is private (§5.3); the
column only ever holds `Money`'s own three letters, so `CHAR(3)` returns it
unpadded.

The escalation adds Catalog's `ProductPublished`, in the reference domain
([E.4.5](appendix-e-reference-domain.md#e45-the-ordering-escalation)), to the
same class, as an `IIntegrationEventHandler<ProductPublished>` writing
`ordering.Products`. A name changed after publication arrives as
`ProductRenamed` instead, which the sample below does not take: the name is
`ProductNameProjection`'s, which is built and takes both events under
`NamedAt`, a watermark apart from `UpdatedAt`, since a rename carries no
thumbnail and may arrive before the publication
([ADR-333](adr/ADR-333-ordering-keeps-each-products-name-and-a-packer-searches-the-products-an-order-could-be-placed-for-2489.md)).
The sample leaves out one thing: its insert writes a name, so the handler first
makes that projection's check of it, and writes no row for a name the
projection drops:

```csharp
public async Task HandleAsync(ProductPublished e, CancellationToken ct)
{
    // One row per product, guarded by that product's own watermark. There
    // is no summary to scan and no array element to find: a thumbnail
    // lands once here, and every order that ever referenced the product
    // shows it on the next read.
    using IDbConnection connection = connections.Create();
    await connection.ExecuteAsync(
        """
        MERGE ordering.Products WITH (HOLDLOCK) AS target
        USING (SELECT ProductId = @ProductId) AS source
            ON target.ProductId = source.ProductId
        WHEN NOT MATCHED THEN
            INSERT (ProductId, Name, NamedAt, ThumbnailUrl, UpdatedAt)
            VALUES (@ProductId, @Name, @OccurredAt, @Thumbnail, @OccurredAt)
        -- The insert branch is what lets this handler arrive before any
        -- order references the product, which is the ordinary case:
        -- PlaceOrder reads ordering.ProductPrices, and the same event
        -- fills that too. Ordinary rather than guaranteed — the two
        -- handlers commit separately, so an order can slip into the gap
        -- between them. HOLDLOCK for the same reason
        -- ProductPriceProjection's upserts carry it: this branch makes
        -- concurrent deliveries for one key able to both insert, and the
        -- endpoint's retry would absorb the violation rather than surface
        -- it. Each OrderSummaries MERGE carries it for the same reason:
        -- §9.4's dispatcher claims with READPAST, so two lifecycle events
        -- for one order can be in flight together.
        -- The name is left alone here: NamedAt orders it, not UpdatedAt.
        WHEN MATCHED AND (target.UpdatedAt IS NULL OR target.UpdatedAt < @OccurredAt) THEN
            UPDATE SET ThumbnailUrl = @Thumbnail, UpdatedAt = @OccurredAt;
        """,
        new { ProductId = e.ProductId, Name = e.Name, Thumbnail = e.ThumbnailUrl, e.OccurredAt });
}
```

> **A watermark belongs to a sequence, not to a row, and that is what the
> table split is really for.** Here, in the reference domain
> ([E.4.5](appendix-e-reference-domain.md#e45-the-ordering-escalation)),
> `UpdatedAt` on `OrderSummaries` is the latest instant of the order's
> placement and status changes, stamped by the events above that carry them
> from Ordering's clock. `ProductPublished` is Catalog's, stamped from
> Catalog's, and holds no position in that sequence at all. Guarding a name on
> the summary by that column would lose data, and needs no fault to do it —
> clock skew between two services is sufficient. A confirmation stamped ahead
> of Catalog's clock would push `UpdatedAt` into the future; the next
> `ProductPublished` then fails `target.UpdatedAt < @OccurredAt`, its name is
> held, and it is marked processed. The order shows the product's old name
> until it is published again.
>
> **A second watermark column on the summary would not separate them either:
> it would be one watermark for as many sequences as the order has
> products.** Every product is its own `ProductPublished` stream, so an update
> of product A at a later `OccurredAt` than one of product B would discard
> B's. Keying the table the way the fact is keyed avoids that:
> `ordering.Products` holds one row and one `UpdatedAt` per product, so each
> stream has a watermark of its own by construction and there is no array
> element to compare.

> **Decision — the summary stores product ids and resolves the name locally.**
> See [ADR-027](adr/ADR-027-the-order-summary-stores-product-ids-and-resolves-the-name-locally.md).

Three details that are easy to miss and expensive to discover later:

- **The `MERGE` is idempotent.** Redelivery of `OrderPlacedDomainEvent` inserts
  nothing new.
- **The status's rank guards against out-of-order delivery — of
  Ordering's lifecycle events, and of nothing else**, in the reference domain
  ([E.4.5](appendix-e-reference-domain.md#e45-the-ordering-escalation)).
  Messages can and do
  arrive out of sequence, especially after a retry. Without this check a
  redelivered `AwaitingPayment` overwrites a `Confirmed` that already followed
  it — and because every lifecycle event feeds this table (above), that
  is a sequence the projection genuinely sees rather than a hypothetical.
  Catalog's `ProductPublished` is a different sequence, does not touch this
  table at all, and is guarded by its own row's watermark in
  `ordering.Products`; the callout above is why that is a second table and not
  a second column.
- **Every lifecycle statement here inserts when the row is absent.** An event
  that arrives late and one that arrives before there is a row are different
  problems, and the status's rank only solves the first. The *early* one
  matches nothing, and an `UPDATE`
  would discard it in silence — no error, no retry, and a summary frozen at
  whatever state it reached. The `WHEN NOT MATCHED` branch is what lets §9.4
  keep saying ordering is not required. The `ProductPublished` handler takes
  that branch for a different reason: its `MERGE` is keyed on the product
  rather than on an order, so an event arriving before anything references
  that product still writes the row — and the first order to reference it
  reads a name that is already there.

### Counting is a claim, not a call

The counters in `RecordPendingFactsAsync` deserve their own note, because the
shape looks like ceremony until the alternative is written out.

An event handler that increments a counter is recording *"this message
arrived"*. The business wants *"this order was placed"*, and those two coincide
only when delivery is exactly-once and ordered — which §9.4 states it is not.
Every simpler version of this code fails one of the two:

| Approach | Fails on |
|---|---|
| Count in the handler | Redelivery. Two messages, two increments, one order |
| Count on rows-affected | Reordering. A cancellation counted before the placement it belongs to, and permanently orphaned if that placement is later abandoned |
| Count on rows-affected, plus an ordering assumption | Nothing, until the assumption stops holding — silently, and only under the load that makes the metric interesting |

The claim pattern survives all three, because it asks the row rather than the
message. Its cost is honest and worth stating: **three extra statements per
projection write**, none of them indexed lookups beyond the primary key. They
ride in the write's own batch and commit with it, so they add no round trip and
no log flush
([ADR-166](adr/ADR-166-the-order-summary-projection-writes-and-claims-in-one-batch-and-one-commit-1562-adding-to-adr-165.md)).
That is real, and it buys a number a finance team can reconcile
against the write model. If the write volume ever makes it not worth paying,
the thing to change is the frequency — a periodic sweep claiming in batches —
not the correctness.

**It does not survive everything, and the case it loses is worth naming.** The
cancellation claim requires `PlacedCounted = 1`. If the `OrderPlaced` row is
abandoned after `OutboxDispatcher.MaxAttempts` (§9.4 permits this and alerts on
it), that flag never flips, and the cancellation is never counted at all. The
claim trades a phantom cancellation for a missing one.

That is the right direction to fail in — `cancelled > placed` is a state the
write model cannot reach, and a metric that reports it is worse than one that
under-reports — but "the right direction" is not "no consequence": the drop is
permanent and silent. What bounds it is an alert that already exists: a row
is left unprocessed at `OutboxDispatcher.MaxAttempts` only after being leased
that many times without its delivery being completed (§9.4,
[ADR-211](adr/ADR-211-the-outbox-claim-counts-each-attempt-so-a-row-whose-failure-is-never-written-still-reaches-the-attempt-cap-2073.md)),
which the abandoned-row alert (§13.6) pages on. Those are dispatcher attempts,
not the `RetryPolicy.RetryLimit` retries of `UseMessageRetry` (§9.8) — that
limit governs a consumer redelivering a message it already received, and a row
that never left the outbox has not reached one. **The metric's correctness
therefore depends on that alert being answered**, which is a dependency worth
stating out loud rather than a property of the pattern.

Replaying an abandoned row after the fix is what closes it, and the claims make
that safe: replay flips `PlacedCounted`, the next write claims the cancellation
behind it, and nothing double-counts because every flag is already set.

### The read side, which is the point

A projection nothing queries is cost without benefit. §6.5's handler is the
level-1 version — it joins the write tables and returns no product data,
because they hold neither an image nor a product's name as it is now.
Escalating replaces it,
here in the reference domain ([E.4.5](appendix-e-reference-domain.md#e45-the-ordering-escalation)):

```csharp
// EDITS the types in §6.5 — same namespace, same names. Escalating a query is
// a change to one slice, not a second slice alongside it. After this, the
// level-1 versions no longer exist.
namespace Ordering.Application.Orders.GetOrderSummaries;

// The fields §6.6 exists for. Level 1 could not return these at any price:
// the images, and each name as it is now, live in Catalog.
//
// LineCount is the order's as placed, Products is what could be named. They
// can differ: a product whose name has not reached ordering.Products, by a publication
// or a rename, resolves to nothing and drops out of
// the list, where the count is written once from the order and never moves.
// LineCount is the one to trust for "how many lines were ordered"; Products
// answers "which of them can be shown", and a client rendering the second against the first
// is what makes the gap visible rather than silent.
public sealed record OrderSummaryDto(
    Guid OrderId,
    string Status,
    decimal Total,
    string Currency,
    int LineCount,
    DateTimeOffset PlacedAt,
    IReadOnlyList<SummaryProduct> Products);

// The element of the DTO above, and nothing else — the column holds bare ids
// and this record is composed on read from ordering.Products. No member name
// crosses the wire, so nothing pins one by attribute: Dapper binds these
// members from the aliases NamesSql spells.
//
// Thumb is NULLABLE and Name is not, and that is Catalog's shape rather than
// storage's: ProductPublished.ThumbnailUrl is `string?`, because a product may
// genuinely have no image. ordering.Products declares the two columns the same
// way one level down, so the nullability is stated once and inherited.
public sealed record SummaryProduct(Guid Id, string Name, string? Thumb);

public sealed class GetOrderSummariesHandler(IDbConnectionFactory connections, ICurrentUser currentUser)
    : IQueryHandler<GetOrderSummariesQuery, CursorPage<OrderSummaryDto>>
{
    // One table and no aggregation — the projection did that work once at
    // write time. Compare the level-1 query in §6.5, which reads and totals
    // every line of the page on every read. The names are a second statement
    // below, keyed and bounded; they are not a join across this one.
    private const string Columns =
        """
        SELECT TOP (@Take) OrderId, Status, Total = TotalAmount, Currency, LineCount, PlacedAt, Products
        FROM ordering.OrderSummaries
        -- Also excludes incomplete rows: a summary created by a status event
        -- that outran its OrderPlaced has a NULL CustomerId and matches no
        -- customer, so a half-built order is never returned. It becomes
        -- visible the moment the MERGE above fills it in.
        WHERE CustomerId = @CustomerId
        """;

    private const string Newest =
        """

        ORDER BY PlacedAt DESC, OrderId DESC;
        """;

    // A first page and a cursor's page, as in §6.5 (ADR-179), with the bound
    // spelled out as its own predicate because the plan left the OR form
    // residual here; OrderSummaryPagePlanTests holds both halves of that.
    private const string FirstSql = Columns + Newest;

    private const string AfterSql =
        Columns +
        """

            AND PlacedAt <= @AfterPlacedAt
            AND (PlacedAt < @AfterPlacedAt OR OrderId < @AfterId)
        """ +
        Newest;

    // One statement for the whole page rather than one per row. The ids
    // arrive as ONE parameter holding a JSON array, not as an expanded IN
    // list, and the difference is a hard limit rather than a preference: a
    // page is clamped (§6.5) and PlaceOrder admits OrderLimits.MaxLines items
    // (§6.4's validator), so an IN list is their product in parameters at the
    // top of its range against SQL Server's ceiling of 2100. The clamp bounds the
    // number of ROWS and multiplies the number of IDS, which is the step that
    // makes "bounded by the same clamp" the wrong reassurance.
    //
    // A product neither a ProductPublished nor a ProductRenamed has named
    // matches no row here and drops out. Note the condition is Ordering's
    // knowledge, not Catalog's act: every product Catalog has published raised
    // ProductPublished, a draft none (ADR-292), and an absent row means no name
    // has reached this table — dropped before the queue was bound, still in
    // flight, or one the column cannot hold (ADR-333). This section then shows
    // a name or shows no product.
    private const string NamesSql =
        """
        SELECT Id = p.ProductId, p.Name, Thumb = p.ThumbnailUrl
        FROM ordering.Products p
        INNER JOIN OPENJSON(@ProductIds) j
            ON p.ProductId = CAST(j.value AS uniqueidentifier);
        """;

    public async Task<CursorPage<OrderSummaryDto>> HandleAsync(GetOrderSummariesQuery query, CancellationToken ct)
    {
        if (!currentUser.TryGetId(out Guid customerId))
            return new CursorPage<OrderSummaryDto>([], null);

        int limit = Math.Clamp(query.Limit, 1, 100);
        (DateTimeOffset PlacedAt, Guid Id)? after = Cursor.Decode(query.Cursor);
        using IDbConnection connection = connections.Create();

        List<SummaryRow> rows = (await connection.QueryAsync<SummaryRow>(
            new CommandDefinition(
                after is null ? FirstSql : AfterSql,
                new
                {
                    // Bound from the principal, not the query — §11.4, and the
                    // same substitution as the level-1 handler in §6.5.
                    CustomerId = customerId,
                    Take = limit + 1,
                    AfterPlacedAt = after?.PlacedAt,
                    AfterId = after?.Id
                },
                cancellationToken: ct))).AsList();

        bool hasMore = rows.Count > limit;
        List<SummaryRow> page = hasMore ? rows.GetRange(0, limit) : rows;

        // Deserialised once and kept. The ids are needed twice — to fetch the
        // names, and to order each row's products — and a second Deserialize
        // call is a second chance for the two readings to disagree.
        Guid[][] lineProducts = [.. page.Select(r => JsonSerializer.Deserialize<Guid[]>(r.Products)!)];
        Guid[] productIds = [.. lineProducts.SelectMany(ids => ids).Distinct()];

        // An empty page is the ordinary first request from a customer with
        // no orders, and skipping saves a round trip that can only return
        // nothing. The guard is not needed for validity: OPENJSON over '[]'
        // is a legal query returning no rows.
        IReadOnlyDictionary<Guid, SummaryProduct> named = productIds.Length == 0
            ? new Dictionary<Guid, SummaryProduct>()
            : (await connection.QueryAsync<SummaryProduct>(
                new CommandDefinition(
                    NamesSql,
                    new { ProductIds = JsonSerializer.Serialize(productIds) },
                    cancellationToken: ct))).ToDictionary(p => p.Id);

        OrderSummaryDto[] items =
        [
            .. page.Select((r, i) =>
                new OrderSummaryDto(
                    r.OrderId,
                    r.Status,
                    r.Total,
                    r.Currency,
                    r.LineCount,
                    r.PlacedAt,
                    [.. lineProducts[i].Where(named.ContainsKey).Select(id => named[id])]))
        ];

        string? next = hasMore && items.Length > 0
            ? Cursor.Encode(items[^1].PlacedAt, items[^1].OrderId)
            : null;

        return new CursorPage<OrderSummaryDto>(items, next);
    }
}
```

> **The column holds a `Guid` array, which is the cheapest way to be certain
> both sides agree.** The parameterless `JsonSerializer` overloads use
> `JsonSerializerOptions.Default`, where `PropertyNameCaseInsensitive` is
> **`false`** — the web defaults that would set it true are not in play on a
> database column. A column holding `{"id": …, "name": …}` would make a
> member rename on the reading record a silent data loss: a `{"id": …}` written
> by the projection does not bind to a constructor parameter called `Id`, and
> the failure is the quiet kind. `System.Text.Json` builds the record through
> its parameterised constructor, leaves every unmatched parameter at its
> default, and returns an array of `Guid.Empty` with null names — no exception,
> no log line, and the `!` above suppresses the only warning within reach of
> it. An array of `Guid` has no member name to mismatch, so the hazard is
> removed rather than guarded.
>
> **[§9.4](09-messaging.md)'s rule that both sides must agree is not satisfied
> by both sides looking similar**, and the surest way to stop having to check
> is to leave the wire nothing to disagree about. `OutboxJson` reaches the same
> place from the other end — it states these settings explicitly rather than
> inheriting them — and carries the sentence worth repeating here: a payload
> that only round-trips because matching is lenient is a payload that will not
> survive a rename.

The index from the DDL above — `(CustomerId, PlacedAt DESC, OrderId DESC)`
including the scalar columns — serves the seek, the ordering and the cursor
predicate. The tiebreaker is a key column because the clustered key the index
would otherwise carry is ascending, and a page ordered `OrderId DESC` over it
sorts every one of the customer's rows. It is
**not** fully covering: `Products` is `NVARCHAR(MAX)` and is left out
deliberately, so each row costs a lookup. That is the right trade at a page of
twenty and the wrong one at a page of a thousand, which is another reason the
`limit` is clamped (§6.5).

The second statement is **one** round trip for the page rather than one per
row, and it seeks a primary key — so what it adds is a key lookup per distinct
product.

**What it is not is bounded by the page clamp.** The clamp bounds rows; each
row carries up to `OrderLimits.MaxLines` items, the cap §6.4's validator
enforces, so the ids multiply to the clamp times that cap at the top of the
range. That is why they travel as one JSON parameter read through `OPENJSON`
rather than as an expanded `IN` list, which at that size exceeds SQL Server's
2100-parameter limit and fails the request outright.

The benefit being bought is visible in the shape of both: no `GROUP BY` and no
cross-service call. What bounds them is **not** the same quantity — the page
clamp bounds the first, and the first multiplied by `OrderLimits.MaxLines`
bounds the second, which is the whole reason the ids travel as one parameter.
Level 1 aggregates `OrderLines` and `OrderCharges` on every read and still
cannot return a product name at any price.

The API must now expose the staleness rather than hide it — for example, by
returning the write-model status on the order detail endpoint (strongly
consistent, single-row read) while the list endpoint serves from the projection.

> **Trap — projecting everything by default.** Each projection is a second copy
> of the truth, with its own bugs, its own rebuild procedure and its own
> monitoring. Add one when a measurement demands it. Keep the rebuild script in
> source control from day one, because you will need it.

---

[← §5 Tactical DDD](05-tactical-ddd.md) · [Index](README.md) · [§7 Persistence →](07-persistence.md)
