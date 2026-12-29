using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Common.Application;
using Common.Infrastructure.Tracing;
using Common.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Ordering.Application.Orders;
using Ordering.Application.Orders.PlaceOrder;
using Ordering.Application.Orders.Pricing;
using Ordering.Domain.Orders;
using Ordering.Infrastructure.Observability;
using Ordering.Infrastructure.Persistence;
using Ordering.Infrastructure.Pricing;
using Ordering.TestSupport;
using Shouldly;
using Xunit;
using PricingRegistration = Ordering.Infrastructure.Pricing.DependencyInjection;

namespace Ordering.Api.Tests;

/// <summary>A code that can be used once, from the order that reserves it to the call that ends it (ADR-352).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class PricingReservationTests : IAsyncLifetime
{
    private const string Once = "ONCE";

    private readonly ServiceFixture _fixture;
    private readonly PromotionEngine _engine = new();
    private readonly WebApplicationFactory<Program> _host;
    private readonly MeterListener _listener = new();
    private readonly ConcurrentQueue<string> _givenUp = [];
    private readonly Guid _product = Guid.CreateVersion7();

    public PricingReservationTests(ServiceFixture fixture)
    {
        _fixture = fixture;
        _host = fixture.DeriveHost(builder => builder
            .UseSetting(PricingRegistration.ModeKey, nameof(PricingMode.External))
            .UseSetting(PricingRegistration.BaseUrlKey, "https://pricing.invalid/")
            .UseSetting(PricingRegistration.ApiKeyKey, "not-a-real-key")
            .ConfigureTestServices(services =>
            {
                services
                    .AddHttpClient(ExternalPricingHop.ClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => _engine);
                services
                    .AddHttpClient(ExternalPricingHop.VisitorClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => _engine);
                services
                    .AddHttpClient(ExternalPricingHop.SettlementClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => _engine);

                // Driven a pass at a time, as the base factory's own workers are (§12.4).
                services.Remove(services.Single(d =>
                    d.ServiceType == typeof(IHostedService) &&
                    d.ImplementationType == typeof(ReservationWorker)));
                services.AddSingleton<ReservationWorker>();
            }));
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Name == "ordering.pricing.reservations.given_up")
                listener.EnableMeasurementEvents(instrument);
        };
        _listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
            _givenUp.Enqueue(string.Join(',', tags.ToArray().Select(tag => $"{tag.Key}={tag.Value}"))));
        _listener.Start();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _fixture.ResetAsync();
        await _fixture.ExecuteAsync(
            "INSERT INTO ordering.ProductPrices (ProductId, Currency, Amount, IsAvailable, UpdatedAt) " +
            "VALUES ({0}, 'EUR', 10, 1, SYSDATETIMEOFFSET())",
            _product);
    }

    public async ValueTask DisposeAsync()
    {
        _listener.Dispose();
        await _host.DisposeAsync();
        _engine.Dispose();
    }

    [Fact]
    public async Task A_code_used_once_is_refused_to_a_second_order_and_free_again_once_the_first_is_cancelled()
    {
        Guid first = await PlacedAsync();

        HttpResponseMessage second = await PlaceAsync();
        second.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        JsonElement refused = await second.Content.ReadFromJsonAsync<JsonElement>(Ct);
        refused.GetProperty("code").GetString().ShouldBe("order.code_refused");
        refused.GetProperty("refusedCode").GetString().ShouldBe(Once);
        refused.GetProperty("reason").GetString().ShouldBe("already-used");
        await PassAsync();
        _engine.Holder.ShouldBe(first, "the refused order's release frees only what was its own");

        await ChangeAsync(first, Cancel);
        await PassAsync();

        _engine.Holder.ShouldBeNull();
        (await RowsAsync()).ShouldBe(0, "nothing is left to settle");
        (await PlacedAsync()).ShouldNotBe(first);
    }

    [Fact]
    public async Task Two_orders_at_once_spend_a_code_used_once_on_one_of_them()
    {
        HttpResponseMessage[] answers = await Task.WhenAll(PlaceAsync(), PlaceAsync());

        answers.Select(answer => answer.StatusCode).ShouldBe(
            [HttpStatusCode.OK, HttpStatusCode.UnprocessableEntity],
            ignoreOrder: true);
        (await _fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM ordering.Orders")).ShouldBe(1);
    }

    [Fact]
    public async Task A_confirmed_orders_reservation_is_committed_once_and_forgotten_when_it_ships()
    {
        Guid order = await PlacedAsync();
        await PassAsync();
        _engine.Ended.ShouldBeEmpty("an order that awaits its payment is owed neither call");

        await ChangeAsync(order, Confirm);
        await PassAsync();
        await PassAsync();

        _engine.Ended.ShouldBe([$"commit {order}"]);
        (await StateAsync(order)).ShouldBe(nameof(PricingReservationState.Committed));

        await ChangeAsync(
            order,
            o =>
            {
                o.StartPacking(new PackerId(Guid.CreateVersion7()), DateTimeOffset.UtcNow, TimeSpan.FromMinutes(5));
                o.MarkPacked(DateTimeOffset.UtcNow);
                o.MarkShipped(TrackingNumber.Of("TRACK-1"), DateTimeOffset.UtcNow);
            });
        await PassAsync();

        (await RowsAsync()).ShouldBe(0, "a shipped order is never cancelled, so nothing more can be owed");
        _engine.Ended.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Each_call_that_ends_a_reservation_runs_in_the_trace_that_placed_its_order()
    {
        ConcurrentQueue<Activity> passes = [];
        using ActivityListener listener = Listen(passes);
        Guid order;
        ActivityTraceId placing;
        using (ActivitySource requests = new("Request"))
        using (Activity request = requests.StartActivity("request").ShouldNotBeNull())
        {
            placing = request.TraceId;
            order = await PlacedAsync();
        }

        await ChangeAsync(order, Confirm);
        await PassAsync();
        await ChangeAsync(order, Cancel);
        await PassAsync();

        _engine.Ended.ShouldBe([$"commit {order}", $"release {order}"]);
        Activity[] calls = [.. passes.Where(pass => Equals(pass.GetTagItem("ordering.order.id"), order))];
        calls.Select(call => call.TraceId).ShouldBe([placing, placing]);
        calls.ShouldAllBe(call => call.ParentSpanId != default);
    }

    [Fact]
    public async Task A_reservation_opened_with_no_trace_is_settled_in_a_trace_of_its_own()
    {
        // As the version without the columns wrote it (§7.4).
        Guid order = await PlacedAsync();
        await _fixture.ExecuteAsync("UPDATE ordering.PricingReservations SET TraceParent = NULL, TraceState = NULL");
        ConcurrentQueue<Activity> passes = [];
        using ActivityListener listener = Listen(passes);

        await ChangeAsync(order, Confirm);
        await PassAsync();

        _engine.Ended.ShouldBe([$"commit {order}"]);
        passes
            .Single(pass => Equals(pass.GetTagItem("ordering.order.id"), order))
            .ParentSpanId.ShouldBe(default);
    }

    [Fact]
    public async Task An_order_cancelled_after_its_commit_is_released()
    {
        Guid order = await PlacedAsync();
        await ChangeAsync(order, Confirm);
        await PassAsync();

        await ChangeAsync(order, Cancel);
        await PassAsync();

        _engine.Ended.ShouldBe([$"commit {order}", $"release {order}"]);
        (await RowsAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task An_order_refused_over_its_total_frees_its_code_at_the_next_pass()
    {
        (await PlaceAsync(quotedTotal: 1m)).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        _engine.Holder.ShouldNotBeNull();

        await PassAsync();

        _engine.Holder.ShouldBeNull();
        await PlacedAsync();
    }

    [Fact]
    public async Task A_reservation_whose_answer_was_lost_is_released()
    {
        _engine.LosesAnswers = true;

        (await PlaceAsync()).StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        _engine.Holder.ShouldNotBeNull("it was taken, and the customer was told the service is down");
        await PassAsync();

        _engine.Holder.ShouldBeNull();
        (await RowsAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task A_reservation_no_order_followed_is_released_when_it_counts_as_abandoned_and_not_before()
    {
        OrderId order = OrderId.New();
        await LedgerAsync(ledger => ledger.OpenAsync(order, Ct));

        await PassAsync();
        _engine.Ended.ShouldBeEmpty("its order may still be on its way");

        await DueAsync();
        await PassAsync();

        _engine.Ended.ShouldBe([$"release {order}"]);
        (await KeepAsync(order)).ShouldBeFalse("a placement that was only slow finds its reservation gone");
    }

    [Fact]
    public async Task A_reservation_is_kept_only_in_the_transaction_that_saves_its_order()
    {
        OrderId order = OrderId.New();
        await LedgerAsync(ledger => ledger.OpenAsync(order, Ct));

        await Should.ThrowAsync<InvalidOperationException>(() =>
            LedgerAsync(async ledger => { await ledger.KeepAsync(order, Ct); }));
        (await StateAsync(order.Value)).ShouldBe(nameof(PricingReservationState.Asked));

        (await KeepAsync(order)).ShouldBeTrue();
        (await StateAsync(order.Value)).ShouldBe(nameof(PricingReservationState.Kept));
    }

    [Fact]
    public async Task A_call_that_fails_backs_off_and_is_made_again()
    {
        Guid order = await PlacedAsync();
        await ChangeAsync(order, Confirm);
        _engine.Down = true;

        await PassAsync();

        (await _fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM ordering.PricingReservations " +
            "WHERE Attempts = 1 AND LockedUntil IS NULL AND NextAttemptAt > SYSDATETIMEOFFSET()")).ShouldBe(1);
        _engine.Down = false;
        await PassAsync();
        _engine.Ended.ShouldBeEmpty("it waits its backoff out");

        await DueAsync();
        await PassAsync();

        _engine.Ended.ShouldBe([$"commit {order}"]);
        _givenUp.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true, "CommitGivenUp", "call=commit")]
    [InlineData(false, "ReleaseGivenUp", "call=release")]
    public async Task A_call_refused_past_its_age_is_given_up_once_and_stays_for_a_person(
        bool confirmed,
        string state,
        string counted)
    {
        Guid order = await PlacedAsync();
        await ChangeAsync(order, confirmed ? Confirm : Cancel);
        _engine.Down = true;
        await PassAsync();
        await _fixture.ExecuteAsync(
            "UPDATE ordering.PricingReservations SET OwedSince = DATEADD(second, {0}, OwedSince)",
            -(int)ExternalPricingHop.GiveUpAge.TotalSeconds);
        await DueAsync();

        await PassAsync();
        _engine.Down = false;
        await PassAsync();

        _engine.Ended.ShouldBeEmpty();
        (await StateAsync(order)).ShouldBe(state);
        _givenUp.ShouldBe([counted]);

        // The runbook's own statement, which hands the row back to the worker.
        await _fixture.ExecuteAsync(
            """
            UPDATE ordering.PricingReservations
            SET
                State         = CASE State WHEN 'CommitGivenUp' THEN 'Kept' ELSE 'GivenBack' END,
                Owed          = NULL,
                OwedSince     = NULL,
                NextAttemptAt = SYSDATETIMEOFFSET()
            WHERE State IN ('CommitGivenUp', 'ReleaseGivenUp');
            """);
        await PassAsync();

        _engine.Ended.ShouldBe([confirmed ? $"commit {order}" : $"release {order}"]);
    }

    [Fact]
    public async Task An_order_cancelled_after_its_commit_was_given_up_is_still_released()
    {
        Guid order = await PlacedAsync();
        await ChangeAsync(order, Confirm);
        await _fixture.ExecuteAsync(
            "UPDATE ordering.PricingReservations SET State = 'CommitGivenUp', Owed = 'Commit', " +
            "OwedSince = DATEADD(day, -2, SYSDATETIMEOFFSET())");

        await ChangeAsync(order, Cancel);
        _engine.Down = true;
        await PassAsync();
        (await StateAsync(order)).ShouldBe(
            nameof(PricingReservationState.Kept),
            "it is being asked for again, and is not a person's to settle");

        _engine.Down = false;
        await DueAsync();
        await PassAsync();

        _engine.Ended.ShouldBe([$"release {order}"], "the release has an age of its own");
        (await RowsAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task A_refused_order_wakes_the_worker_but_not_while_the_service_is_down()
    {
        HeldClock clock = new();
        using ReservationWorker worker = ActivatorUtilities.CreateInstance<ReservationWorker>(_host.Services, clock);
        await worker.StartAsync(Ct);

        try
        {
            // The clock has not ticked, so this pass is the wake's.
            _engine.Down = true;
            (await PlaceAsync()).StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
            await UntilAsync(async () => await _fixture.ScalarAsync<int>(
                "SELECT Value = COUNT(*) FROM ordering.PricingReservations WHERE Attempts = 1") == 1);
            _engine.Down = false;
            (await PlaceAsync(quotedTotal: 1m)).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

            // Long enough for a pass that the wake had started, as the one above was.
            await Task.Delay(TimeSpan.FromSeconds(1), Ct);
            _engine.Holder.ShouldNotBeNull("the last pass settled nothing, so the next is the tick's");

            clock.Tick();
            await UntilAsync(() => Task.FromResult(_engine.Holder is null));
        }
        finally
        {
            await worker.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task The_settling_calls_have_a_circuit_of_their_own_that_a_worker_can_open()
    {
        // Off the built host, as the customers' own hop is checked (§9.7).
        HttpCircuitBreakerStrategyOptions circuit = _host.Services
            .GetRequiredService<IOptionsMonitor<HttpStandardResilienceOptions>>()
            .Get($"{ExternalPricingHop.SettlementClientName}-standard")
            .CircuitBreaker;
        circuit.MinimumThroughput.ShouldBe(ExternalPricingHop.SettlementMinimumThroughput);
        circuit.SamplingDuration.ShouldBe(ExternalPricingHop.SettlementSamplingDuration);

        Guid order = await PlacedAsync();
        await ChangeAsync(order, Confirm);
        _engine.Down = true;
        for (int pass = 0; pass < ExternalPricingHop.CircuitBreakerMinimumThroughput; pass++)
        {
            await DueAsync();
            await PassAsync();
        }

        _engine.Down = false;

        (await PlaceAsync()).StatusCode.ShouldBe(
            HttpStatusCode.UnprocessableEntity,
            "the service is asked and refuses a used code, which an open circuit would have answered 503");
    }

    private static ActivityListener Listen(ConcurrentQueue<Activity> passes)
    {
        ActivityListener listener = new()
        {
            ShouldListenTo = source => source.Name is "Request" or StagedTrace.ClaimSourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (activity.Source.Name == StagedTrace.ClaimSourceName)
                    passes.Enqueue(activity);
            }
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    /// <summary>The budget's cancellation is the failure.</summary>
    private static async Task UntilAsync(Func<Task<bool>> met)
    {
        using CancellationTokenSource bound = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        bound.CancelAfter(TimeSpan.FromSeconds(30));
        while (!await met())
            await Task.Delay(TimeSpan.FromMilliseconds(20), bound.Token);
    }

    private static void Confirm(Order order)
    {
        order.ConfirmStock(DateTimeOffset.UtcNow);
        order.ConfirmPayment(PaymentReference.Of("pay-1"), DateTimeOffset.UtcNow);
    }

    private static void Cancel(Order order) =>
        order.Cancel(CancellationReason.CustomerRequest, CancellationOrigin.User, DateTimeOffset.UtcNow);

    private async Task<Guid> PlacedAsync()
    {
        HttpResponseMessage placed = await PlaceAsync();
        placed.StatusCode.ShouldBe(HttpStatusCode.OK, await placed.Content.ReadAsStringAsync(Ct));
        Guid id = await placed.Content.ReadFromJsonAsync<Guid>(Ct);
        _engine.Holder.ShouldBe(id);
        return id;
    }

    private async Task<HttpResponseMessage> PlaceAsync(decimal? quotedTotal = null)
    {
        using HttpClient client = _host.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, Guid.CreateVersion7().ToString());
        client.DefaultRequestHeaders.Add(TestAuthHandler.PermissionsHeader, OrderingPermissions.Write);

        // As the edge's client does, which the in-memory handler does not.
        if (Activity.Current is { } current)
            client.DefaultRequestHeaders.Add("traceparent", current.Id);

        return await client.PostAsJsonAsync(
            "/v1/orders",
            new PlaceOrderCommand(
                Guid.CreateVersion7(),
                [new PlaceOrderItem(_product, 2m)],
                new AddressDto("1 Test Street", null, "Almaty", "050000", "KZ"),
                "EUR",
                Codes: [Once],
                QuotedTotal: quotedTotal),
            Ct);
    }

    private async Task ChangeAsync(Guid id, Action<Order> change)
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        IOrderRepository orders = scope.ServiceProvider.GetRequiredService<IOrderRepository>();
        change((await orders.GetAsync(new OrderId(id), Ct))!);
        await db.SaveChangesAsync(Ct);
    }

    private async Task LedgerAsync(Func<IReservationLedger, Task> ask)
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        await ask(scope.ServiceProvider.GetRequiredService<IReservationLedger>());
    }

    private async Task<bool> KeepAsync(OrderId order)
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(Ct);
            bool kept = await scope.ServiceProvider.GetRequiredService<IReservationLedger>().KeepAsync(order, Ct);
            await transaction.CommitAsync(Ct);
            return kept;
        });
    }

    private Task<int> PassAsync() => _host.Services.GetRequiredService<ReservationWorker>().RunOnceAsync(Ct);

    private Task DueAsync() =>
        _fixture.ExecuteAsync("UPDATE ordering.PricingReservations SET NextAttemptAt = SYSDATETIMEOFFSET()");

    private Task<int> RowsAsync() =>
        _fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM ordering.PricingReservations");

    private Task<string> StateAsync(Guid order) =>
        _fixture.ScalarAsync<string>(
            "SELECT Value = State FROM ordering.PricingReservations WHERE OrderId = {0}",
            order);

    /// <summary>A pricing service whose one code can be used once, as the document says it reserves.</summary>
    private sealed class PromotionEngine : HttpMessageHandler
    {
        private readonly Lock _gate = new();

        public Guid? Holder { get; private set; }

        /// <summary>Each call that ended a reservation and was answered.</summary>
        public List<string> Ended { get; } = [];

        public bool Down { get; set; }

        /// <summary>Whether a reservation is taken and its answer never arrives.</summary>
        public bool LosesAnswers { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            lock (_gate)
                return Task.FromResult(Answer(request));
        }

        private HttpResponseMessage Answer(HttpRequestMessage request)
        {
            if (Down)
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);

            string[] path = request.RequestUri!.AbsolutePath.Trim('/').Split('/');
            if (path is ["v1", "reservations", string key] && request.Method == HttpMethod.Put)
                return Reserve(Guid.Parse(key));
            if (path is not ["v1", "reservations", string ended, string call])
                return new HttpResponseMessage(HttpStatusCode.NotFound);

            Ended.Add($"{call} {ended}");
            if (call == "release" && Holder == Guid.Parse(ended))
                Holder = null;
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        private HttpResponseMessage Reserve(Guid order)
        {
            if (Holder is { } holder && holder != order)
            {
                return Json(
                    HttpStatusCode.UnprocessableEntity,
                    new { code = Once, reason = "already-used" });
            }

            Holder = order;
            return LosesAnswers
                ? new HttpResponseMessage(HttpStatusCode.BadGateway)
                : Json(
                    HttpStatusCode.OK,
                    new
                    {
                        charges = Array.Empty<object>(),
                        discounts = new[] { new { kind = "promotion", amountMinor = 300, code = Once } }
                    });
        }

        private static HttpResponseMessage Json(HttpStatusCode status, object body) =>
            new(status) { Content = new StringContent(JsonSerializer.Serialize(body), null, "application/json") };
    }
}
