using System.Text.Encodings.Web;
using System.Text.Json;
using Common.Domain;
using Common.Infrastructure.Outbox;
using Common.TestSupport;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shipping.Application.Carrier;
using Shipping.Domain.Shipments;
using Shipping.Infrastructure.Carrier;
using Shipping.Infrastructure.Fulfilment;
using Shipping.TestSupport;
using Shouldly;
using WireMock.Server;
using Xunit;

namespace Shipping.Worker.Tests;

/// <summary>Fulfilment cases ending in a carrier fault, each on its own host, as the breaker they fill opens.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class FulfilmentFaultTests : IAsyncLifetime
{
    /// <summary>Short of <c>CarrierHop.AttemptTimeout</c>, so the answer is journalled within the attempt.</summary>
    private static readonly TimeSpan StallPerAttempt = TimeSpan.FromSeconds(3);

    private readonly ServiceFixture _fixture;
    private readonly FulfilmentSteps _steps;
    private readonly WireMockServer _carrier = ServiceFixture.StartCarrier();
    private readonly ShippingWorkerFactory _host;

    public FulfilmentFaultTests(ServiceFixture fixture)
    {
        _fixture = fixture;
        _steps = new FulfilmentSteps(fixture);
        _host = fixture.NewWorkerHost(_carrier.Urls[0] + "/");
    }

    public ValueTask InitializeAsync() => new(_fixture.ResetAsync());

    public ValueTask DisposeAsync()
    {
        try
        {
            _host.Dispose();
        }
        finally
        {
            _carrier.Stop();
        }

        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_carrier_that_is_down_backs_the_row_off_and_keeps_it()
    {
        Guid order = await PackAsync("SIM-DOWN");

        // From the engine's clock and before the pass, since the failure stamps NextAttemptAt from SYSDATETIMEOFFSET().
        DateTimeOffset before = await _steps.DatabaseNowAsync();

        (await PassAsync()).ShouldBe(0);
        DateTimeOffset after = await _steps.DatabaseNowAsync();

        (await _steps.StatusAsync(order)).ShouldBe("Pending");
        (await _steps.AttemptsAsync(order)).ShouldBe(1);
        await AssertAttemptDueWithinAsync(order, before, after, attemptsBefore: 0);
        FulfilmentSteps.BookingCalls(_carrier).ShouldBe(
            CarrierHop.MaxRetryAttempts + 1,
            "the pipeline retries a 503 inside the one call");
    }

    [Fact]
    public async Task A_row_past_the_ladders_cap_waits_the_capped_step_and_no_longer()
    {
        Guid order = await PackAsync("SIM-DOWN");
        int attemptsBefore = OutboxDispatcher.BackoffAttemptCap + 3;
        await _fixture.SetAttemptsAsync(new ShipmentId(await _steps.ShipmentIdAsync(order)), attemptsBefore);

        DateTimeOffset before = await _steps.DatabaseNowAsync();
        (await PassAsync()).ShouldBe(0);
        DateTimeOffset after = await _steps.DatabaseNowAsync();

        (await _steps.AttemptsAsync(order)).ShouldBe(attemptsBefore + 1);
        await AssertAttemptDueWithinAsync(order, before, after, attemptsBefore);
    }

    [Fact]
    public async Task A_backoff_the_database_refuses_is_logged_as_the_backoffs_and_the_pass_still_ends()
    {
        Guid order = await PackAsync("SIM-DOWN");
        await using IAsyncDisposable refused = await RefuseBackOffAsync("Attempts");

        // Unguarded, the backoff's fault escaped the row and ended the pass.
        int moved = -1;
        await Should.NotThrowAsync(async () => moved = await PassAsync());

        moved.ShouldBe(0);
        _host.CapturedLogs.Everything.ShouldContain(
            line => line.StartsWith("Backing off shipment", StringComparison.Ordinal));
        (await _steps.AttemptsAsync(order)).ShouldBe(0, "the refused write wrote nothing");
    }

    [Fact]
    public async Task A_booking_whose_answer_was_lost_is_learned_and_withdrawn_after_the_order_is_cancelled()
    {
        Guid order = await PackAsync("050000");

        using (ServiceFixture.CarrierAnswers(_carrier, FulfilmentSteps.BookingPath, 503, method: "POST"))
            (await PassAsync()).ShouldBe(0, "the answer to the booking never arrives");

        await _steps.PublishAsync(FulfilmentSteps.Cancelled(order));
        (await _steps.StatusAsync(order)).ShouldBe("Pending", "the carrier may hold a booking nobody has recorded");

        await _steps.ClearBackoffAsync(order);
        (await PassAsync()).ShouldBe(1, "the repeated key learns the reference");
        (await _steps.StatusAsync(order)).ShouldBe("Booked");

        (await PassAsync()).ShouldBe(1, "the claim takes a booked row whose cancellation was requested");

        (await _steps.StatusAsync(order)).ShouldBe("Voided");
        Keys(FulfilmentSteps.BookingPath).Distinct().ShouldHaveSingleItem()
            .ShouldBe($"book:{await _steps.ShipmentIdAsync(order)}");
        string reference = await _steps.ReferenceAsync(order);
        Keys($"{FulfilmentSteps.BookingPath}/{reference}/cancel").ShouldHaveSingleItem()
            .ShouldBe($"cancel:{await _steps.ShipmentIdAsync(order)}");
    }

    [Fact]
    public async Task A_cancelled_shipment_whose_address_was_never_read_is_voided_without_asking_anybody()
    {
        Guid order = await PackAsync("050000");
        _fixture.Ordering.Fail(StatusCode.Unavailable);
        (await PassAsync()).ShouldBe(0, "the owner's outage fails the row before anything is sent");
        int asked = _fixture.Ordering.Calls.Count(called => called == order);

        await _steps.PublishAsync(FulfilmentSteps.Cancelled(order));
        await _steps.ClearBackoffAsync(order);
        (await PassAsync()).ShouldBe(1);

        (await _steps.StatusAsync(order)).ShouldBe("Voided");
        _fixture.Ordering.Calls.Count(called => called == order).ShouldBe(asked);
        FulfilmentSteps.BookingCalls(_carrier).ShouldBe(0, "no address was saved, so no booking was sent");
        await ShouldNameTheUnknownBookingAsync(order, "an erasure may have deleted an address a booking had carried");
    }

    [Fact]
    public async Task A_cancelled_shipment_past_its_give_up_age_names_the_booking_the_carrier_may_hold()
    {
        Guid order = await PackAsync("SIM-DOWN");
        (await PassAsync()).ShouldBe(0);
        await _steps.PublishAsync(FulfilmentSteps.Cancelled(order));
        int calls = FulfilmentSteps.BookingCalls(_carrier);

        TimeSpan age = _host.Services.GetRequiredService<IOptions<FulfilmentOptions>>().Value.GiveUpAge!.Value;
        await _steps.AgeAsync(order, age + TimeSpan.FromMinutes(1));
        await _steps.ClearBackoffAsync(order);
        (await PassAsync()).ShouldBe(1);

        (await _steps.ReasonAsync(order)).ShouldBe(FulfilmentWorker.GaveUpReason);
        FulfilmentSteps.BookingCalls(_carrier).ShouldBe(calls, "past the age the carrier may have forgotten the key");
        await ShouldNameTheUnknownBookingAsync(order, "the order's review names no booking");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_order_its_owner_no_longer_answers_names_a_booking_only_if_an_earlier_pass_took_it(bool taken)
    {
        Guid order = await PackAsync("SIM-DOWN");
        if (taken)
            (await PassAsync()).ShouldBe(0);

        // What an erasure leaves when it lands after the booking: no address here, and none at the owner.
        await DeleteAddressAsync(order);
        _fixture.Ordering.Addresses.TryRemove(order, out _);
        await _steps.ClearBackoffAsync(order);
        (await PassAsync()).ShouldBe(1);

        (await _steps.ReasonAsync(order)).ShouldBe("no_such_order");
        if (taken)
            await ShouldNameTheUnknownBookingAsync(order, "the first pass sent a booking and heard nothing");
        else
            _host.CapturedLogs.Everything.ShouldNotContain(line => line.Contains("was ended without"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_erased_subjects_shipment_names_the_booking_an_earlier_pass_may_have_sent(bool stored)
    {
        Guid order = await PackAsync("SIM-DOWN");
        (await PassAsync()).ShouldBe(0);
        Guid subject = _fixture.Ordering.Addresses[order].CustomerId;
        Guid request = Guid.CreateVersion7();
        await _fixture.ExecuteAsync(
            """
            INSERT INTO shipping.PersonalDataErasures (RequestId, SubjectHash, Count, ErasedAt)
            VALUES ({0}, {1}, 0, SYSDATETIMEOFFSET());
            """,
            request,
            PersonalDataErasure.HashSubject(request, subject));
        if (!stored)
            await DeleteAddressAsync(order);

        await _steps.ClearBackoffAsync(order);
        (await PassAsync()).ShouldBe(1);

        (await _steps.StatusAsync(order)).ShouldBe("Unfulfillable");
        await ShouldNameTheUnknownBookingAsync(order, "the first pass sent a booking and heard nothing");
    }

    [Fact]
    public async Task Two_passes_overlapping_claim_one_row_once()
    {
        Guid order = await PackAsync("050000");

        // WireMock.Net journals a request once its response is produced, hence the stall short of the attempt timeout.
        using IDisposable stalled = ServiceFixture.CarrierAnswers(
            _carrier,
            FulfilmentSteps.BookingPath,
            503,
            method: "POST",
            delay: StallPerAttempt);

        Task<int> first = PassAsync();
        await FulfilmentSteps.WaitUntil(() => Task.FromResult(FulfilmentSteps.BookingCalls(_carrier) >= 1));
        (await PassAsync()).ShouldBe(0, "the second pass skipped a leased row");

        // Zero for the first pass too: the row's catch backs the fault off inside CarrierHop's total.
        (await first).ShouldBe(0);

        (await _steps.StatusAsync(order)).ShouldBe("Pending");
        (await _steps.AttemptsAsync(order)).ShouldBe(1, "one pass failed on the row, and the other never took it");
        FulfilmentSteps.BookingCalls(_carrier).ShouldBe(
            CarrierHop.MaxRetryAttempts + 1,
            "every request in the journal belongs to the first pass");
    }

    [Fact]
    public async Task No_log_line_holds_the_address()
    {
        // Two faults on one row, each logged with its exception: the owner's before the address, the carrier's after.
        Guid faulted = await _steps.PackAsync(FulfilmentSteps.Kazakh with { PostalCode = "SIM-DOWN" });
        _fixture.Ordering.Fail(StatusCode.Unavailable);
        (await PassAsync()).ShouldBe(0, "the owner's outage fails the row before its address is read");

        await _steps.PackAsync(FulfilmentSteps.Kazakh);
        (await PassAsync()).ShouldBe(1, "the row confirmed second is the one not backed off");

        await _steps.ClearBackoffAsync(faulted);
        (await PassAsync()).ShouldBe(0, "the carrier's fault fails the row with its address in hand");
        (await _steps.AttemptsAsync(faulted)).ShouldBe(2);

        // Raw and JSON-escaped, as the adapter's serialiser escapes non-ASCII; both hosts, as the collection's consumes
        // the events this one's passes follow.
        string[] parts = ["Абай", "пәтер", "Алматы"];
        string[] needles =
            [.. parts, .. parts.Select(p => JsonEncodedText.Encode(p, JavaScriptEncoder.Default).ToString())];
        string[] captured = [.. _fixture.CapturedLogs.Everything, .. _host.CapturedLogs.Everything];

        captured.ShouldNotContain(line => needles.Any(needle => line.Contains(needle, StringComparison.Ordinal)));
        captured.ShouldContain(
            line => line.Contains(FulfilmentSteps.BookingPath, StringComparison.Ordinal),
            "a capture that missed the booking the address travelled on would assert nothing");
        captured.ShouldContain(
            line => line.StartsWith("Grpc.Core.RpcException", StringComparison.Ordinal),
            "a capture that dropped the owner's exception would search none of it");
        captured.ShouldContain(
            line => line.StartsWith(typeof(CarrierUnavailableException).FullName!, StringComparison.Ordinal),
            "a capture that dropped the carrier's exception would search none of what held the address");
    }

    private Task DeleteAddressAsync(Guid order) =>
        _fixture.ExecuteAsync("DELETE FROM shipping.DeliveryAddresses WHERE OrderId = {0};", order);

    private async Task ShouldNameTheUnknownBookingAsync(Guid order, string because)
    {
        string named = $"Shipment {await _steps.ShipmentIdAsync(order)} on order {order} was ended without";
        _host.CapturedLogs.Everything.ShouldContain(
            line => line.StartsWith(named, StringComparison.Ordinal),
            because);
    }

    private string[] Keys(string path) =>
    [
        .. _carrier.LogEntries
            .Where(e => e.RequestMessage!.Path == path)
            .Select(e => e.RequestMessage!.Headers!["Idempotency-Key"].Single())
    ];

    private Task<int> PassAsync() =>
        _host.Services
            .GetRequiredService<FulfilmentWorker>()
            .RunOnceAsync(TestContext.Current.CancellationToken);

    // The postal code is the only part a case varies, and it is what the simulator scripts.
    private Task<Guid> PackAsync(string postalCode) =>
        _steps.PackAsync(new DeliveryAddress("1 Abay Avenue", null, "Almaty", postalCode, "KZ"));

    // FulfilmentClaims.FailSql's wait, the dispatcher's ladder, held at both ends: a unit slipped to minutes or a
    // dropped cap moves the due time past the top, and a dropped step moves it under the bottom.
    private async Task AssertAttemptDueWithinAsync(
        Guid order,
        DateTimeOffset before,
        DateTimeOffset after,
        int attemptsBefore)
    {
        TimeSpan wait = OutboxBackoffRule.Ladder(attemptsBefore);
        DateTimeOffset due = await _steps.NextAttemptAtAsync(order);

        due.ShouldBeGreaterThanOrEqualTo(before + wait, "a failed pass is never due sooner than the ladder");
        due.ShouldBeLessThanOrEqualTo(after + wait, "nor later than the ladder, however far up it is");
    }

    // A real SQL fault in the backoff write and nowhere else: the claim's UPDATE leaves the column alone, and the
    // backoff's adds one to it. NOCHECK, so the rows already there are not judged.
    private async Task<IAsyncDisposable> RefuseBackOffAsync(string column)
    {
        await _fixture.ExecuteAsync(
            $"ALTER TABLE shipping.Shipments WITH NOCHECK ADD CONSTRAINT CK_Test_RefuseBackOff CHECK ({column} = 0);");
        return new Restored(_fixture);
    }

    private sealed class Restored(ServiceFixture fixture) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() =>
            await fixture.ExecuteAsync("ALTER TABLE shipping.Shipments DROP CONSTRAINT CK_Test_RefuseBackOff;");
    }
}
