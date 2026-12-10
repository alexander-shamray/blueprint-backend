using System.Text.Json;
using Common.Application;
using Common.Domain;
using Grpc.Core;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shipping.Application.Carrier;
using Shipping.Application.Shipments;
using Shipping.Domain.Shipments;
using Shipping.Infrastructure.Fulfilment;
using Shipping.OrderingStub;
using Shipping.TestSupport;
using Shouldly;
using Xunit;
using MessagingRegistration = Shipping.Infrastructure.Messaging.DependencyInjection;

namespace Shipping.Worker.Tests;

/// <summary>The fulfilment worker end to end over the collection's containers and stubs (§12.4).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ShipmentFulfilmentTests(ServiceFixture fixture) : IAsyncLifetime
{
    /// <summary>
    /// Several margins and inside the give-up age, so a check asked from the pass rather than the shipment's creation
    /// answers differently and the row is still retried (ADR-139).
    /// </summary>
    private static readonly TimeSpan ShipmentAge = TimeSpan.FromDays(3);

    private readonly FulfilmentSteps _steps = new(fixture);

    public ValueTask InitializeAsync() => new(fixture.ResetAsync());

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Every_event_in_the_consumes_column_is_bound_on_the_queue()
    {
        // Provable only against a real broker, as the harness replaces the UsingRabbitMq callback; healthy first, since
        // an endpoint declares its bindings as it starts (§13.5).
        BusHealthStatus health = await fixture.Factory.Services
            .GetRequiredService<IBusControl>()
            .WaitForHealthStatus(BusHealthStatus.Healthy, FulfilmentSteps.Deadline);
        health.ShouldBe(BusHealthStatus.Healthy);

        string[] bound = await fixture.BindingsAsync(MessagingRegistration.EventsQueue);

        bound.ShouldContain("Common.Contracts.Ordering.V2:OrderConfirmed");
        bound.ShouldContain("Common.Contracts.Ordering.V1:OrderCancelled");

        // On a queue of its own, which no release before ADR-314's reads (ADR-026).
        string[] packing = await fixture.BindingsAsync(MessagingRegistration.PackingQueue);
        packing.ShouldContain("Common.Contracts.Ordering.V2:OrderPacked");
        bound.ShouldNotContain("Common.Contracts.Ordering.V2:OrderPacked");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_packed_order_is_booked_once_whichever_of_its_two_events_arrives_first(bool packedFirst)
    {
        // Both create the shipment until the release after ADR-314's stops the confirmation's doing so (ADR-026).
        Guid order = Guid.CreateVersion7();
        fixture.Ordering.Addresses[order] = FulfilmentSteps.Stub(FulfilmentSteps.Kazakh);

        if (packedFirst)
        {
            await _steps.PublishAsync(FulfilmentSteps.Packed(order));
            await _steps.PublishAsync(FulfilmentSteps.Confirmed(order));
        }
        else
        {
            await _steps.PublishAsync(FulfilmentSteps.Confirmed(order));
            await _steps.PublishAsync(FulfilmentSteps.Packed(order));
        }
        await fixture.WaitUntilAttemptDueAsync(order);

        (await fixture.RunFulfilmentPassAsync()).ShouldBe(1);

        (await _steps.StatusAsync(order)).ShouldBe("Booked");
        (await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM shipping.Shipments WHERE OrderId = {0}",
            order)).ShouldBe(1);
    }

    [Fact]
    public async Task A_confirmed_order_is_booked_and_the_address_round_trips_to_the_carrier()
    {
        Guid order = await _steps.ConfirmAsync(FulfilmentSteps.Kazakh);

        (await fixture.RunFulfilmentPassAsync()).ShouldBe(1);

        (await _steps.StatusAsync(order)).ShouldBe("Booked");
        (await _steps.ReferenceAsync(order)).ShouldBe("crr_SIM-OK");
        (await _steps.LockedUntilAsync(order)).ShouldBeNull(
            "the pass that claimed the row released it through Shipment.ReleaseClaim");
        BookingBody().ShouldContain(
            "ә ғ қ ң ө ұ ү һ і",
            Case.Sensitive,
            "nvarchar end to end: a Cyrillic code page anywhere in the path would answer question marks");
        BookingBody().ShouldContain("пәтер 12");
        BookingBody().ShouldContain("Алматы");
    }

    [Fact]
    public async Task An_owner_that_refuses_leaves_the_shipment_pending_until_it_answers()
    {
        Guid order = await _steps.ConfirmAsync(FulfilmentSteps.Kazakh);

        // One refusal, not two: a gRPC status is asked once, and a second queued would fail the recovery pass below.
        fixture.Ordering.Fail(StatusCode.PermissionDenied);

        (await fixture.RunFulfilmentPassAsync()).ShouldBe(0);

        (await _steps.StatusAsync(order)).ShouldBe("Pending");
        (await _steps.AttemptsAsync(order)).ShouldBe(1);

        await _steps.ClearBackoffAsync(order);
        (await fixture.RunFulfilmentPassAsync()).ShouldBe(1, "the stub recovered and the row was still there");
        (await _steps.StatusAsync(order)).ShouldBe("Booked");
        (await _steps.AttemptsAsync(order)).ShouldBe(0, "a released claim resets the backoff");
    }

    [Fact]
    public async Task An_order_the_owner_does_not_know_is_unfulfillable_and_is_not_retried()
    {
        Guid order = await _steps.ConfirmAsync(address: null);

        await fixture.RunFulfilmentPassAsync();

        (await _steps.StatusAsync(order)).ShouldBe("Unfulfillable");
        (await _steps.ReasonAsync(order)).ShouldBe("no_such_order");

        await _steps.ClearBackoffAsync(order);
        (await fixture.RunFulfilmentPassAsync()).ShouldBe(0, "a terminal row is outside the claim");
    }

    [Fact]
    public async Task An_address_is_not_saved_back_for_a_subject_Shipping_has_already_erased()
    {
        // The owner has not anonymised the order yet, so it still answers with the subject's address (§11.7).
        Guid customer = Guid.CreateVersion7();
        Guid order = await ConfirmForAsync(customer);
        await RecordErasureAsync(customer);

        (await fixture.RunFulfilmentPassAsync()).ShouldBe(1);

        (await _steps.StatusAsync(order)).ShouldBe("Unfulfillable");
        (await _steps.ReasonAsync(order)).ShouldBe("personal_data_erased");
        (await fixture.AddressCountAsync(new OrderId(order))).ShouldBe(0, "nothing of the subject's is saved back");
        FulfilmentSteps.BookingCalls(fixture.Carrier).ShouldBe(0, "the carrier is never given the address");
    }

    [Fact]
    public async Task A_pass_that_finds_an_erased_subjects_stored_address_deletes_it_and_books_nothing()
    {
        // A crash after the save and before the delete leaves this row; the retry finds it and must not book it.
        Guid customer = Guid.CreateVersion7();
        Guid order = await ConfirmForAsync(customer);
        await fixture.ExecuteAsync(
            """
            INSERT INTO shipping.DeliveryAddresses (OrderId, CustomerId, Line1, City, PostalCode, Country, FetchedAt)
            VALUES ({0}, {1}, '1 Abay Avenue', 'Almaty', '050000', 'KZ', SYSDATETIMEOFFSET());
            """,
            order,
            customer);
        await RecordErasureAsync(customer);

        (await fixture.RunFulfilmentPassAsync()).ShouldBe(1);

        (await _steps.StatusAsync(order)).ShouldBe("Unfulfillable");
        (await fixture.AddressCountAsync(new OrderId(order))).ShouldBe(0);
        FulfilmentSteps.BookingCalls(fixture.Carrier).ShouldBe(0);
    }

    [Fact]
    public async Task An_erasure_recorded_before_the_shipment_was_created_still_ends_it()
    {
        // Open, so the owner may still name the subject: the holder's own row bounds nothing (ADR-092).
        Guid customer = Guid.CreateVersion7();
        await RecordErasureAsync(customer);
        Guid order = await ConfirmForAsync(customer);

        (await fixture.RunFulfilmentPassAsync()).ShouldBe(1);

        (await _steps.StatusAsync(order)).ShouldBe("Unfulfillable");
        (await _steps.ReasonAsync(order)).ShouldBe("personal_data_erased");
        FulfilmentSteps.BookingCalls(fixture.Carrier).ShouldBe(0);
    }

    [Fact]
    public async Task A_request_that_closed_before_the_shipment_was_created_is_not_asked_and_the_order_is_booked()
    {
        // Closed, so the owner had anonymised the subject before the shipment existed to read from it (ADR-139).
        Guid customer = Guid.CreateVersion7();
        Guid order = await ConfirmAgedForAsync(customer);
        await RecordErasureAsync(
            customer,
            closedAgo: ShipmentAge + PersonalDataErasure.ClockMargin + TimeSpan.FromHours(1));

        (await fixture.RunFulfilmentPassAsync()).ShouldBe(1);

        (await _steps.StatusAsync(order)).ShouldBe("Booked");
        FulfilmentSteps.BookingCalls(fixture.Carrier).ShouldBe(1);
    }

    [Fact]
    public async Task A_request_that_closed_inside_the_margin_before_the_shipment_still_ends_it()
    {
        // The margin is what covers the owner's, Shipping's and Privacy's clocks disagreeing (ADR-139).
        Guid customer = Guid.CreateVersion7();
        Guid order = await ConfirmAgedForAsync(customer);
        await RecordErasureAsync(
            customer,
            closedAgo: ShipmentAge + PersonalDataErasure.ClockMargin - TimeSpan.FromHours(1));

        (await fixture.RunFulfilmentPassAsync()).ShouldBe(1);

        (await _steps.StatusAsync(order)).ShouldBe("Unfulfillable");
        (await _steps.ReasonAsync(order)).ShouldBe("personal_data_erased");
        FulfilmentSteps.BookingCalls(fixture.Carrier).ShouldBe(0);
    }

    [Fact]
    public async Task A_request_that_closed_after_the_shipment_but_past_the_margin_before_the_pass_still_ends_it()
    {
        // Asked from the shipment's creation, not the pass: a row retried for days still reads the address (ADR-139).
        Guid customer = Guid.CreateVersion7();
        Guid order = await ConfirmAgedForAsync(customer);
        await RecordErasureAsync(customer, closedAgo: ShipmentAge - TimeSpan.FromHours(1));

        (await fixture.RunFulfilmentPassAsync()).ShouldBe(1);

        (await _steps.StatusAsync(order)).ShouldBe("Unfulfillable");
        (await _steps.ReasonAsync(order)).ShouldBe("personal_data_erased");
        FulfilmentSteps.BookingCalls(fixture.Carrier).ShouldBe(0);
    }

    [Fact]
    public async Task An_order_placed_under_the_erasure_that_names_its_customer_is_booked()
    {
        // The customer erased themselves, then ordered again: Ordering stamped the order with the request (ADR-099).
        Guid customer = Guid.CreateVersion7();
        Guid request = await RecordErasureAsync(customer);
        Guid order = await ConfirmForAsync(customer, [request]);

        (await fixture.RunFulfilmentPassAsync()).ShouldBe(1);

        (await _steps.StatusAsync(order)).ShouldBe("Booked");
        (await fixture.AddressCountAsync(new OrderId(order))).ShouldBe(1);
        FulfilmentSteps.BookingCalls(fixture.Carrier).ShouldBe(1);
    }

    [Fact]
    public async Task An_erasure_the_order_was_not_placed_under_still_ends_it()
    {
        // The list skips only the requests it names: a later request for the same customer deletes the shipment.
        Guid customer = Guid.CreateVersion7();
        Guid earlier = await RecordErasureAsync(customer);
        Guid order = await ConfirmForAsync(customer, [earlier]);
        await RecordErasureAsync(customer);

        (await fixture.RunFulfilmentPassAsync()).ShouldBe(1);

        (await _steps.StatusAsync(order)).ShouldBe("Unfulfillable");
        (await _steps.ReasonAsync(order)).ShouldBe("personal_data_erased");
        FulfilmentSteps.BookingCalls(fixture.Carrier).ShouldBe(0);
    }

    [Fact]
    public async Task An_erasure_recorded_for_another_subject_leaves_the_address_to_be_saved_and_booked()
    {
        // The control for the case above: the same audit table holds a row, and it is not this customer's.
        Guid order = await ConfirmForAsync(Guid.CreateVersion7());
        await RecordErasureAsync(Guid.CreateVersion7());

        (await fixture.RunFulfilmentPassAsync()).ShouldBe(1);

        (await _steps.StatusAsync(order)).ShouldBe("Booked");
        (await fixture.AddressCountAsync(new OrderId(order))).ShouldBe(1);
    }

    [Fact]
    public async Task A_shipment_pending_past_its_give_up_age_is_unfulfillable_and_leaves_the_claim_for_good()
    {
        Guid order = await _steps.ConfirmAsync(FulfilmentSteps.Kazakh);
        await _steps.AgeAsync(order, GiveUpAge() + TimeSpan.FromMinutes(1));

        (await fixture.RunFulfilmentPassAsync()).ShouldBe(1);

        (await _steps.StatusAsync(order)).ShouldBe("Unfulfillable");
        (await _steps.ReasonAsync(order)).ShouldBe(FulfilmentWorker.GaveUpReason);
        fixture.Ordering.Calls.ShouldNotContain(order, "past the age nobody is asked for the address");
        FulfilmentSteps.BookingCalls(fixture.Carrier).ShouldBe(0, "past the age nothing is booked");

        await _steps.ClearBackoffAsync(order);
        (await fixture.RunFulfilmentPassAsync()).ShouldBe(0, "a terminal row is outside the claim");
    }

    [Fact]
    public async Task A_shipment_inside_its_give_up_age_is_still_retried()
    {
        // The control for the case above: a failing owner and a row a minute
        // short of the age, which backs off rather than ending.
        Guid order = await _steps.ConfirmAsync(FulfilmentSteps.Kazakh);
        await _steps.AgeAsync(order, GiveUpAge() - TimeSpan.FromMinutes(1));
        fixture.Ordering.Fail(StatusCode.PermissionDenied);

        (await fixture.RunFulfilmentPassAsync()).ShouldBe(0);

        (await _steps.StatusAsync(order)).ShouldBe("Pending");
        (await _steps.AttemptsAsync(order)).ShouldBe(1);
    }

    [Fact]
    public async Task A_carrier_that_refuses_the_address_makes_the_shipment_unfulfillable()
    {
        Guid order = await _steps.ConfirmAsync(FulfilmentSteps.Kazakh with { PostalCode = "SIM-REFUSED" });

        await fixture.RunFulfilmentPassAsync();

        (await _steps.StatusAsync(order)).ShouldBe("Unfulfillable");
        (await _steps.ReasonAsync(order)).ShouldBe("address_not_serviceable");
    }

    [Fact]
    public async Task A_crash_between_the_carriers_answer_and_the_commit_books_once_at_the_carrier()
    {
        Guid order = await _steps.ConfirmAsync(FulfilmentSteps.Kazakh);
        using CommitFault fault = fixture.FailNextCommit();

        // Zero rather than a throw: the fault is not transient, so the pass's per-row catch backs the row off.
        (await fixture.RunFulfilmentPassAsync()).ShouldBe(0);
        (await _steps.AttemptsAsync(order)).ShouldBe(1);

        await _steps.ClearBackoffAsync(order);
        (await fixture.RunFulfilmentPassAsync()).ShouldBe(1);

        fault.Fired.ShouldBeTrue("the first pass booked and then failed its commit");
        FulfilmentSteps.BookingCalls(fixture.Carrier).ShouldBe(
            2,
            "the second pass repeated the call rather than skipping it");
        BookingKeys().Distinct().ShouldHaveSingleItem().ShouldBe($"book:{await _steps.ShipmentIdAsync(order)}");
        (await _steps.ReferenceAsync(order)).ShouldBe("crr_SIM-OK");
        (await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM shipping.DeliveryAddresses WHERE OrderId = {0}",
            order)).ShouldBe(1);
    }

    [Fact]
    public async Task A_lapsed_lease_is_taken_by_another_pass()
    {
        Guid order = await _steps.ConfirmAsync(FulfilmentSteps.Kazakh);
        await fixture.ExecuteAsync(
            "UPDATE shipping.Shipments SET LockedUntil = DATEADD(second, -1, SYSDATETIMEOFFSET()) WHERE OrderId = {0};",
            order);

        (await fixture.RunFulfilmentPassAsync()).ShouldBe(1, "a lease in the past is no lease");
    }

    [Fact]
    public async Task A_pass_that_throws_leaves_the_host_running()
    {
        // The claim failing, not a row, as RunOnceAsync catches per row; an unreachable database makes the pass throw.
        using ShippingWorkerFactory broken = new(Unreachable.Sql, Unreachable.Rabbit);
        FulfilmentWorker worker = broken.Services.GetRequiredService<FulfilmentWorker>();

        await Should.ThrowAsync<Exception>(() => worker.RunOnceAsync(TestContext.Current.CancellationToken));

        await worker.StartAsync(TestContext.Current.CancellationToken);

        // Two of the loop's own lines, which the direct call above never logs: only a tick after the first writes the
        // second, so a loop that logs once and returns ends the wait on IsCompleted instead.
        await FulfilmentSteps.WaitUntil(() =>
            Task.FromResult(ClaimFailures(broken) >= 2 || worker.ExecuteTask!.IsCompleted));

        // ExecuteTask is the loop: faulted is the host on its way down under the default
        // BackgroundServiceExceptionBehavior, and finished is a replica that never polls again.
        worker.ExecuteTask!.IsCompleted.ShouldBeFalse();
        ClaimFailures(broken).ShouldBeGreaterThanOrEqualTo(2);

        await worker.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Cancel_then_despatch_voids_a_pending_shipment_and_never_books_it()
    {
        Guid order = await _steps.ConfirmAsync(FulfilmentSteps.Kazakh);

        await _steps.PublishAsync(FulfilmentSteps.Cancelled(order));

        (await _steps.StatusAsync(order)).ShouldBe("Voided");
        (await fixture.RunFulfilmentPassAsync()).ShouldBe(0);
        FulfilmentSteps.BookingCalls(fixture.Carrier).ShouldBe(
            0,
            "spec section 6: a Pending shipment is voided at once and is never booked");
    }

    [Fact]
    public async Task Cancel_before_confirm_leaves_a_tombstone_the_confirmation_finds()
    {
        Guid order = Guid.CreateVersion7();
        fixture.Ordering.Addresses[order] = FulfilmentSteps.Stub(FulfilmentSteps.Kazakh);

        await _steps.PublishAsync(FulfilmentSteps.Cancelled(order));
        await _steps.PublishAsync(FulfilmentSteps.Confirmed(order));

        (await _steps.StatusAsync(order)).ShouldBe("Voided");
        (await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM shipping.Shipments WHERE OrderId = {0}",
            order)).ShouldBe(1);
    }

    [Fact]
    public async Task A_cancellation_of_a_booked_shipment_asks_the_carrier_and_voids_it()
    {
        Guid order = await _steps.ConfirmAsync(FulfilmentSteps.Kazakh);
        await fixture.RunFulfilmentPassAsync();

        await _steps.PublishAsync(FulfilmentSteps.Cancelled(order));
        (await _steps.StatusAsync(order)).ShouldBe("Booked", "tracking continues until the carrier answers");

        await fixture.RunFulfilmentPassAsync();

        (await _steps.StatusAsync(order)).ShouldBe("Voided");
        CancelKeys().ShouldHaveSingleItem().ShouldBe($"cancel:{await _steps.ShipmentIdAsync(order)}");
    }

    [Fact]
    public async Task A_carrier_that_says_it_is_too_late_stamps_the_refusal_and_leaves_it_booked()
    {
        Guid order = await _steps.ConfirmAsync(FulfilmentSteps.Kazakh with { PostalCode = "SIM-LATE" });
        await fixture.RunFulfilmentPassAsync();
        await _steps.PublishAsync(FulfilmentSteps.Cancelled(order));

        await fixture.RunFulfilmentPassAsync();

        (await _steps.StatusAsync(order)).ShouldBe("Booked");
        (await fixture.ScalarAsync<int>(
            """
            SELECT Value = COUNT(*)
            FROM shipping.Shipments
            WHERE OrderId = {0}
                AND CancellationRefusedAt IS NOT NULL
            """,
            order)).ShouldBe(1, "the saga's review row is the record of the disagreement");
        (await fixture.RunFulfilmentPassAsync()).ShouldBe(0, "a refused cancellation is outside the claim");
    }

    [Fact]
    public async Task A_cancellation_unanswered_past_the_give_up_age_is_recorded_as_refused_without_asking_again()
    {
        // ADR-054: the silence is recorded as the refusal, and the age is checked before the carrier is asked.
        Guid order = await _steps.ConfirmAsync(FulfilmentSteps.Kazakh);
        await fixture.RunFulfilmentPassAsync();
        await _steps.PublishAsync(FulfilmentSteps.Cancelled(order));
        ShipmentId id = new(await _steps.ShipmentIdAsync(order));
        await fixture.AgeCancellationAsync(id, GiveUpAge() + TimeSpan.FromMinutes(1));

        (await fixture.RunFulfilmentPassAsync()).ShouldBe(1);

        (await _steps.StatusAsync(order)).ShouldBe("Booked", "the parcel may be moving, so tracking goes on");
        (await fixture.ScalarAsync<int>(
            """
            SELECT Value = COUNT(*)
            FROM shipping.Shipments
            WHERE OrderId = {0}
                AND CancellationRefusedAt IS NOT NULL
            """,
            order)).ShouldBe(1);
        CancelKeys().ShouldBeEmpty("past the age the carrier is not asked again");
        fixture.CapturedLogs.Everything.ShouldContain(
            line => line.Contains("did not answer the cancellation", StringComparison.Ordinal));

        await _steps.ClearBackoffAsync(order);
        (await fixture.RunFulfilmentPassAsync()).ShouldBe(0, "a refused cancellation is outside the claim");
    }

    [Fact]
    public async Task A_fulfilment_pass_leaves_the_tracking_pass_s_count_alone()
    {
        // Each worker clears only its own count (ADR-054).
        Shipment shipment = await fixture.BookedAsync("SIM-LATE");
        await fixture.RequestCancellationAsync(shipment.Id);
        await fixture.SetPollAttemptsAsync(shipment.Id, 2);

        (await fixture.RunFulfilmentPassAsync()).ShouldBe(1);

        (await fixture.PollAttemptsAsync(shipment.Id)).ShouldBe(2);
    }

    [Fact]
    public async Task Despatch_then_cancel_is_a_no_op_and_the_goods_move()
    {
        Guid order = await _steps.ConfirmAsync(FulfilmentSteps.Kazakh);
        await fixture.RunFulfilmentPassAsync();
        (await DespatchAsync(order)).ShouldBeTrue();

        // A repeat on a fresh scope: the load by order must bring the tracking rows, or the key is inserted twice.
        (await DespatchAsync(order)).ShouldBeFalse();

        await _steps.PublishAsync(FulfilmentSteps.Cancelled(order));

        (await _steps.StatusAsync(order)).ShouldBe("Dispatched");
        (await fixture.RunFulfilmentPassAsync()).ShouldBe(0, "a despatched shipment is outside the claim");
        CancelKeys().ShouldBeEmpty("the carrier is told nothing about a parcel already collected");
    }

    private static int ClaimFailures(ShippingWorkerFactory host) =>
        host.CapturedLogs.Everything.Count(
            line => line.StartsWith("Fulfilment claim failed", StringComparison.Ordinal));

    private TimeSpan GiveUpAge() =>
        fixture.Factory.Services.GetRequiredService<IOptions<FulfilmentOptions>>().Value.GiveUpAge!.Value;

    // Parsed rather than searched: the adapter's serialiser escapes every
    // non-ASCII character, so the raw body holds none of the address's text.
    private string BookingBody()
    {
        string body = fixture.Carrier.LogEntries
            .Single(e => e.RequestMessage!.Path == FulfilmentSteps.BookingPath)
            .RequestMessage!.Body!;

        using JsonDocument sent = JsonDocument.Parse(body);
        JsonElement address = sent.RootElement.GetProperty("address");

        return string.Join(
            '\n',
            address.GetProperty("line1").GetString(),
            address.GetProperty("line2").GetString(),
            address.GetProperty("city").GetString());
    }

    private string[] BookingKeys() => Keys(path => path == FulfilmentSteps.BookingPath);

    private string[] CancelKeys() => Keys(path => path.EndsWith("/cancel", StringComparison.Ordinal));

    private string[] Keys(Func<string, bool> path) =>
    [
        .. fixture.Carrier.LogEntries
            .Where(e => path(e.RequestMessage!.Path))
            .Select(e => e.RequestMessage!.Headers!["Idempotency-Key"].Single())
    ];

    /// <summary>Records the carrier's collection scan through the repository; true if it moved the shipment.</summary>
    private async Task<bool> DespatchAsync(Guid order)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        IShipmentRepository shipments = scope.ServiceProvider.GetRequiredService<IShipmentRepository>();

        return await unitOfWork.ExecuteAsync(
            async ct =>
            {
                Shipment shipment = await shipments.GetByOrderAsync(new OrderId(order), ct) ??
                    throw new InvalidOperationException("The shipment the test confirmed is absent.");

                DateTimeOffset now = DateTimeOffset.UtcNow;
                bool moved = shipment.Record("evt-collected", TrackingStatus.Collected, now, now);

                await unitOfWork.SaveChangesAsync(ct);

                return moved;
            },
            TestContext.Current.CancellationToken);
    }

    private async Task<Guid> ConfirmForAsync(Guid customer, IReadOnlyList<Guid>? erasedUnder = null)
    {
        Guid order = Guid.CreateVersion7();
        DeliveryAddress address = FulfilmentSteps.Kazakh;

        fixture.Ordering.Addresses[order] = new StubAddress(
            customer,
            address.Line1,
            address.Line2,
            address.City,
            address.PostalCode,
            address.Country);

        await _steps.PublishAsync(FulfilmentSteps.Confirmed(order, erasedUnder));
        await fixture.WaitUntilAttemptDueAsync(order);

        return order;
    }

    /// <summary>Confirms an order and moves its shipment's <c>CreatedAt</c> back by <see cref="ShipmentAge"/>, so the
    /// creation and the pass fall more than <see cref="PersonalDataErasure.ClockMargin"/> apart (ADR-139).</summary>
    private async Task<Guid> ConfirmAgedForAsync(Guid customer)
    {
        Guid order = await ConfirmForAsync(customer);
        await _steps.AgeAsync(order, ShipmentAge);

        return order;
    }

    /// <summary>The audit row a holder writes: the request, the salted hash and a count, and nothing else; closed
    /// <paramref name="closedAgo"/> before now when Privacy's close has reached it.</summary>
    private async Task<Guid> RecordErasureAsync(Guid subject, TimeSpan? closedAgo = null)
    {
        Guid request = Guid.CreateVersion7();

        await fixture.ExecuteAsync(
            """
            INSERT INTO shipping.PersonalDataErasures (RequestId, SubjectHash, Count, ErasedAt, ClosedAt)
            VALUES ({0}, {1}, 0, SYSDATETIMEOFFSET(),
                CASE WHEN {2} < 0 THEN NULL ELSE DATEADD(second, -{2}, SYSDATETIMEOFFSET()) END);
            """,
            request,
            PersonalDataErasure.HashSubject(request, subject),
            closedAgo is { } ago ? (int)ago.TotalSeconds : -1);

        return request;
    }
}
