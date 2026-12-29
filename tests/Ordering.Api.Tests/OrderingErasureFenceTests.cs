using System.Data.Common;
using System.Diagnostics;
using Common.Application;
using Common.Infrastructure.Persistence;
using Common.TestSupport;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Application.Carts.Sharing;
using Ordering.Application.Carts.Sharing.ReturnSharedCart;
using Ordering.Application.Orders;
using Ordering.Application.Orders.PlaceOrder;
using Ordering.Application.Orders.Pricing;
using Ordering.Application.Privacy;
using Ordering.Application.Privacy.ErasePersonalData;
using Ordering.Domain.Carts;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;
using Ordering.Infrastructure.Carts;
using Ordering.Infrastructure.Persistence;
using Ordering.Infrastructure.Projections;
using Ordering.TestSupport;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>An erasure misses nothing a placement, its projection or a return writes meanwhile (ADR-137).</summary>
/// <remarks>
/// Each side runs in its own <see cref="EfUnitOfWork"/> with a pause on one insert, so the other starts while the first
/// holds its lock.
/// </remarks>
[Collection(nameof(IntegrationCollection))]
public sealed class OrderingErasureFenceTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);

    private static readonly Guid Subject = new("dddddddd-dddd-dddd-dddd-dddddddddddd");

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_placement_waits_for_an_erasure_that_found_no_order_and_is_then_placed_under_it()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid product = await SeedPriceAsync();
        Guid request = Guid.CreateVersion7();
        using PauseBefore pause = new("INSERT INTO [ordering].[PersonalDataErasures]");

        Task<Result<int>> erasure = EraseAsync(request, pause, ct);
        (await pause.Reached.Task.WaitAsync(Deadline, ct))
            .ShouldBeTrue("the erasure has run its statements and not yet written its audit row");

        Task<Result<Guid>> placed = PlaceAsync(product, pause: null, ct);

        await StillWaitingAsync(placed, ct);

        pause.Release.SetResult();
        await erasure.WaitAsync(Deadline, ct);
        Guid order = (await placed.WaitAsync(Deadline, ct)).Value;

        (await fixture.ScalarAsync<string>(
            """
            SELECT Value = ErasedUnder
            FROM ordering.Orders
            WHERE Id = {0}
                AND CustomerId = {1}
            """,
            order,
            Subject)).ShouldBe($"[\"{request}\"]", "the placement waited, then read the audit row and stamped it");
    }

    [Fact]
    public async Task An_erasure_waits_for_a_placement_that_read_no_request_and_then_erases_its_order()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid product = await SeedPriceAsync();
        using PauseBefore pause = new("INSERT INTO [ordering].[Orders]");

        Task<Result<Guid>> placed = PlaceAsync(product, pause, ct);
        (await pause.Reached.Task.WaitAsync(Deadline, ct))
            .ShouldBeTrue("the placement has read the erasures and not yet inserted its order");

        Task<Result<int>> erasure = EraseAsync(Guid.CreateVersion7(), pause: null, ct);

        await StillWaitingAsync(erasure, ct);

        pause.Release.SetResult();
        Guid order = (await placed.WaitAsync(Deadline, ct)).Value;
        (await erasure.WaitAsync(Deadline, ct)).Value.ShouldBe(1, "the erasure waited, then found the order");

        (await fixture.ScalarAsync<Guid>(
            "SELECT Value = CustomerId FROM ordering.Orders WHERE Id = {0}",
            order)).ShouldBe(Guid.Empty);
    }

    [Fact]
    public async Task An_erasure_waits_for_a_placement_being_projected_and_then_takes_the_buyer_off_its_summary()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid order = await fixture.SeedOrderAsync(Subject);

        // Holds the summary's key, so the projection stops at its insert with the order already read.
        await using SqlConnection blocker = new(fixture.ConnectionString);
        await blocker.OpenAsync(ct);
        await using DbTransaction held = await blocker.BeginTransactionAsync(ct);
        int session = await blocker.ExecuteScalarAsync<int>(
            new CommandDefinition("SELECT @@SPID", transaction: held, cancellationToken: ct));
        await blocker.ExecuteAsync(
            new CommandDefinition(
                "SELECT OrderId FROM ordering.OrderSummaries WITH (UPDLOCK, HOLDLOCK) WHERE OrderId = @order",
                new { order },
                held,
                cancellationToken: ct));

        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        Task projected = scope.ServiceProvider
            .GetServices<IProjectionHandler<OrderPlacedDomainEvent>>()
            .OfType<OrderSummaryProjection>()
            .Single()
            .HandleAsync(
                new OrderPlacedDomainEvent(
                    new OrderId(order),
                    new CustomerId(Subject),
                    Money.Of(19.99m, "EUR"),
                    [new OrderLineSnapshot(OrderLineId.New(), ProductId.New(), 1, Money.Of(19.99m, "EUR"))],
                    [],
                    DateTimeOffset.UtcNow),
                ct);
        await BlockedByAsync(session, ct);

        Task<Result<int>> erasure = EraseAsync(Guid.CreateVersion7(), pause: null, ct);

        await StillWaitingAsync(erasure, ct);

        await held.CommitAsync(ct);
        await projected.WaitAsync(Deadline, ct);
        (await erasure.WaitAsync(Deadline, ct)).Value.ShouldBe(2, "the erasure waited, then found the summary");

        (await fixture.ScalarAsync<int>(
            """
            SELECT Value = COUNT(*)
            FROM ordering.OrderSummaries
            WHERE OrderId = {0}
                AND CustomerId IS NULL
                AND PlacedAt IS NOT NULL
            """,
            order)).ShouldBe(1);
    }

    [Fact]
    public async Task An_erasure_waits_for_a_copy_being_returned_to_its_subject_and_then_deletes_it()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ProductId product = ProductId.New();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        CustomerId recipient = new(Guid.CreateVersion7());
        Cart cart = Cart.Open(new CustomerId(Subject), "EUR", now);
        cart.Set(product, 1m, "EUR", now);
        SharedCart shared = SharedCart.Of(cart, SharedCartToken.Mint(), now.AddDays(1));
        Cart copy = Cart.Open(recipient, "EUR", now);
        copy.Adopt(shared, now);
        copy.Set(product, 2m, "EUR", now);
        await InUnitAsync(
            pause: null,
            (db, _) =>
            {
                db.AddRange(shared, copy);
                return Task.FromResult(true);
            },
            ct);
        using PauseBefore pause = new("INSERT INTO [ordering].[ReturnedCarts]");

        Task<Result<int>> returned = InUnitAsync(
            pause,
            (db, token) => new ReturnSharedCartHandler(
                    new CartRepository(db),
                    new SharedCartRepository(db),
                    new ReturnedCartRepository(db),
                    new PersonalDataErasureRepository(db, new Caller(recipient.Value), new CustomerLockQueue()),
                    new Caller(recipient.Value),
                    TimeProvider.System)
                .HandleAsync(new ReturnSharedCartCommand(Token: null), token),
            ct);
        (await pause.Reached.Task.WaitAsync(Deadline, ct))
            .ShouldBeTrue("the recipient holds their own lock, which the subject's erasure does not ask for");

        Task<Result<int>> erasure = EraseAsync(Guid.CreateVersion7(), pause: null, ct);

        await StillWaitingAsync(erasure, ct);

        pause.Release.SetResult();
        (await returned.WaitAsync(Deadline, ct)).IsSuccess.ShouldBeTrue();
        (await erasure.WaitAsync(Deadline, ct)).Value.ShouldBe(2, "the link, and what came back by it");
        (await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM ordering.ReturnedCarts")).ShouldBe(0);
        (await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM ordering.Carts")).ShouldBe(
            1,
            "the recipient's copy is their own");
    }

    [Fact]
    public async Task A_lock_held_past_the_wait_is_a_typed_fault_and_not_the_engines()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;

        await using SqlConnection holder = new(fixture.ConnectionString);
        await holder.OpenAsync(ct);
        await using DbTransaction held = await holder.BeginTransactionAsync(ct);
        await holder.ExecuteAsync(
            new CommandDefinition(
                """
                EXEC sp_getapplock @Resource = @r, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 0
                """,
                new { r = $"ordering.erasure.subject.{Subject:N}" },
                held,
                cancellationToken: ct));

        long asked = Stopwatch.GetTimestamp();

        // Waits out the lock's ten seconds, which is the cost of proving the timeout rather than a stand-in for it.
        CustomerLockNotTakenException thrown = await Should.ThrowAsync<CustomerLockNotTakenException>(
            () => EraseAsync(Guid.CreateVersion7(), pause: null, ct));

        thrown.InnerException.ShouldBeOfType<SqlException>().Number
            .ShouldBe(PersonalDataErasureRepository.LockNotTakenNumber);
        thrown.InnerException.Message.ShouldContain("sp_getapplock returned -1.");
        Stopwatch.GetElapsedTime(asked).ShouldBeGreaterThanOrEqualTo(PersonalDataErasureRepository.LockWait);
    }

    /// <summary>What one customer can take of the pool is bounded, and their erasure is not refused for it (ADR-430).
    /// </summary>
    [Fact]
    public async Task A_customers_requests_past_the_queue_for_their_lock_are_refused_at_once_and_an_erasure_waits()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        CustomerLockQueue queue = new();
        TaskCompletionSource held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> holder = LockAsync(
            queue,
            new Caller(Subject),
            () =>
            {
                held.TrySetResult();
                return release.Task;
            },
            ct);

        try
        {
            await held.Task.WaitAsync(Deadline, ct);
            Task<bool>[] waiting =
            [
                .. Enumerable
                    .Range(0, CustomerLockQueue.MaxWaiting)
                    .Select(_ => LockAsync(queue, new Caller(Subject), () => Task.CompletedTask, ct))
            ];
            await FullAsync(queue, ct);

            CustomerLockNotTakenException refused = await Should.ThrowAsync<CustomerLockNotTakenException>(
                () => LockAsync(queue, new Caller(Subject), () => Task.CompletedTask, ct));
            refused.QueueFull.ShouldBeTrue();
            Task<bool> message = LockAsync(queue, new Caller(subject: null), () => Task.CompletedTask, ct);
            await StillWaitingAsync(message, ct);

            release.SetResult();
            (await holder.WaitAsync(Deadline, ct)).ShouldBeTrue();
            (await Task.WhenAll(waiting).WaitAsync(Deadline, ct)).ShouldAllBe(taken => taken);
            (await message.WaitAsync(Deadline, ct)).ShouldBeTrue();
            queue.Customers.ShouldBe(0, "an entry kept for each customer served would never be freed");
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task A_wait_the_engine_ends_early_is_asked_for_again()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using PauseBefore pause = new("INSERT INTO [ordering].[PersonalDataErasures]");
        Task<Result<int>> holder = EraseAsync(Guid.CreateVersion7(), pause, ct);
        (await pause.Reached.Task.WaitAsync(Deadline, ct)).ShouldBeTrue("the first erasure holds the lock");
        ShortenFirstLockWait shorten = new();

        Task<Result<int>> waiter = EraseAsync(Guid.CreateVersion7(), shorten, ct);
        await Task.WhenAny(shorten.AskedAgain.Task, waiter).WaitAsync(Deadline, ct);
        pause.Release.SetResult();

        await holder.WaitAsync(Deadline, ct);
        (await waiter.WaitAsync(Deadline, ct)).IsSuccess.ShouldBeTrue("its transaction outlived the refusal");
        shorten.AskedAgain.Task.IsCompletedSuccessfully.ShouldBeTrue("the first wait ended while the lock was held");
    }

    /// <summary>One unit that takes the subject's lock and holds it for as long as the work runs.</summary>
    private Task<bool> LockAsync(CustomerLockQueue queue, Caller caller, Func<Task> work, CancellationToken ct) =>
        InUnitAsync(
            pause: null,
            async (db, token) =>
            {
                await new PersonalDataErasureRepository(db, caller, queue).LockSubjectAsync(Subject, token);
                await work();
                return true;
            },
            ct);

    /// <summary>Returns once the subject's queue is full, since the units reach it in their own time.</summary>
    private static async Task FullAsync(CustomerLockQueue queue, CancellationToken ct)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + Deadline;

        while (queue.TryEnter(Subject))
        {
            queue.Leave(Subject);
            DateTimeOffset.UtcNow.ShouldBeLessThan(deadline, "the units never filled the queue");
            await Task.Delay(TimeSpan.FromMilliseconds(50), ct);
        }
    }

    /// <summary>Fails with the unit's own fault when it ends early, since that names the lock's result.</summary>
    private static async Task StillWaitingAsync(Task unit, CancellationToken ct)
    {
        if (await Task.WhenAny(unit, Task.Delay(Wait, ct)) != unit)
            return;

        await unit;
        Assert.Fail("the unit finished while the other still held the lock");
    }

    /// <summary>Returns once a request is waiting on the given session, read from the server's own view.</summary>
    private async Task BlockedByAsync(int session, CancellationToken ct)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + Deadline;

        while (await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id = {0}",
            session) == 0)
        {
            DateTimeOffset.UtcNow.ShouldBeLessThan(deadline, "the projection never reached the held summary");
            await Task.Delay(TimeSpan.FromMilliseconds(50), ct);
        }
    }

    /// <summary>Priced before the unit opens, as the pipeline prices it (§6.3).</summary>
    private Task<Result<Guid>> PlaceAsync(Guid product, PauseBefore? pause, CancellationToken ct)
    {
        PlaceOrderCommand command = new(
            Guid.CreateVersion7(),
            [new PlaceOrderItem(product, 1)],
            new AddressDto("1 Test Street", null, "Almaty", "050000", "KZ"),
            "EUR");
        PricedOrderContext pricing = new();
        BuiltInPricing step = new(new PricingOptions());
        OrderPricer pricer = new(
            new ProjectedPriceReader(fixture.Factory.Services.GetRequiredService<IDbConnectionFactory>()),
            step,
            new Caller(Subject),
            new TaxOptions(),
            new PricingOptions());

        return new PlaceOrderPricing(pricer, step, pricing, new NoMarkers(), new IdempotencyContext()).HandleAsync(
            command,
            () => InUnitAsync(
                pause,
                (db, token) => new PlaceOrderHandler(
                        new OrderRepository(db),
                        pricing,
                        step,
                        new PersonalDataErasureRepository(db, new Caller(Subject), new CustomerLockQueue()),
                        new CartRepository(db),
                        new Caller(Subject),
                        fixture.Factory.Services.GetRequiredService<IPriceHoldRules>(),
                        TimeProvider.System)
                    .HandleAsync(command, token),
                ct),
            ct);
    }

    private Task<Result<int>> EraseAsync(Guid request, DbCommandInterceptor? pause, CancellationToken ct) =>
        InUnitAsync(
            pause,
            (db, token) => new ErasePersonalDataHandler(
                    new SqlOrderPersonalDataStore(db),
                    new PersonalDataErasureRepository(db, new Caller(subject: null), new CustomerLockQueue()),
                    TimeProvider.System)
                .HandleAsync(new ErasePersonalDataCommand(request, Subject), token),
            ct);

    /// <summary>§6.3's unit as the transaction behaviour runs it, on a context of the test's own.</summary>
    private async Task<TResult> InUnitAsync<TResult>(
        DbCommandInterceptor? pause,
        Func<OrderingDbContext, CancellationToken, Task<TResult>> work,
        CancellationToken ct)
    {
        DbContextOptionsBuilder<OrderingDbContext> options =
            new DbContextOptionsBuilder<OrderingDbContext>().UseSqlServer(fixture.ConnectionString);

        if (pause is not null)
            options.AddInterceptors(pause);

        await using OrderingDbContext db = new(options.Options);
        EfUnitOfWork unit = new(db);

        return await unit.ExecuteAsync(
            async token =>
            {
                TResult result = await work(db, token);
                await unit.SaveChangesAsync(token);
                return result;
            },
            ct);
    }

    private async Task<Guid> SeedPriceAsync()
    {
        Guid product = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            """
            INSERT INTO ordering.ProductPrices (ProductId, Currency, Amount, IsAvailable, UpdatedAt)
            VALUES ({0}, 'EUR', 19.99, 1, SYSDATETIMEOFFSET())
            """,
            product);

        return product;
    }

    /// <summary>Has the engine end a unit's first wait for the lock at once, as SQL Server can.</summary>
    private sealed class ShortenFirstLockWait : DbCommandInterceptor
    {
        private int _asks;

        public TaskCompletionSource AskedAgain { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("sp_getapplock", StringComparison.Ordinal))
            {
                if (++_asks == 1)
                    command.Parameters[1].Value = 1;
                else
                    AskedAgain.TrySetResult();
            }

            return ValueTask.FromResult(result);
        }
    }

    /// <summary>Holds a unit at the first command whose text holds the given insert, until released.</summary>
    private sealed class PauseBefore(string insert) : DbCommandInterceptor, IDisposable
    {
        public TaskCompletionSource<bool> Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains(insert, StringComparison.Ordinal))
            {
                Reached.TrySetResult(true);
                await Release.Task.WaitAsync(cancellationToken);
            }

            return result;
        }

        // So a failed assertion leaves no unit holding the subject's applock for the tests after it.
        public void Dispose() => Release.TrySetResult();
    }
}
