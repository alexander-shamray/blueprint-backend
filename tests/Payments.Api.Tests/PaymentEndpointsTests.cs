using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Payments.Api.Endpoints;
using Payments.Application.Admin.GetPayment;
using Payments.Domain.Intents;
using Payments.TestSupport;
using Shouldly;
using Xunit;

namespace Payments.Api.Tests;

/// <summary>§6.5's read side through its endpoint, over the migrated schema its SQL names.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class PaymentEndpointsTests(ServiceFixture fixture) : IAsyncLifetime
{
    // Four distinct instants, an hour and a day apart, so a crossed pair cannot pass.
    private static readonly DateTimeOffset Placed = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Cancelled = new(2026, 3, 2, 11, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset IntentCreated = new(2026, 3, 3, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Voided = new(2026, 3, 4, 13, 0, 0, TimeSpan.Zero);

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_refunded_payment_reads_its_record_intent_and_refund()
    {
        Guid order = Guid.CreateVersion7();
        await SeedAsync(order, authorised: true, refunded: true);

        using HttpClient client = Admin();

        PaymentView? view = await client.GetFromJsonAsync<PaymentView>(
            $"/v1/payments/{order}",
            TestContext.Current.CancellationToken);

        view.ShouldNotBeNull();
        view.OrderId.ShouldBe(order);
        view.Intent!.Status.ShouldBe("Authorised");
        view.Intent.Reference.ShouldBe("psp_x");
        view.Intent.DeclineReason.ShouldBeNull();
        view.Intent.ActionKind.ShouldBeNull();
        view.Intent.ActionExpiresAt.ShouldBeNull();

        // ADR-258: the void is the order's one row of money back, under the order's id.
        RefundView refund = view.Refunds.ShouldHaveSingleItem();
        refund.ShouldBe(new RefundView(
            order,
            "Void",
            "Succeeded",
            42.10m,
            "EUR",
            "order_cancelled",
            "psp_x",
            Voided,
            Voided,
            null));

        // The money, and the currency the char(3) column round-trips.
        view.Intent.Amount.ShouldBe(42.10m);
        view.Intent.Currency.ShouldBe("EUR");

        // Each stamp against the instant that seeded it, since a crossed pair leaves every one of them set.
        view.Order.PlacedAt.ShouldBe(Placed);
        view.Order.CancelledAt.ShouldBe(Cancelled);
        view.Intent.CreatedAt.ShouldBe(IntentCreated);
    }

    [Fact]
    public async Task A_captured_payment_reads_each_of_its_refunds_oldest_first()
    {
        // ADR-258: several an order, each under its own id with its status, reason and instants.
        Guid order = Guid.CreateVersion7();
        Guid first = Guid.CreateVersion7();
        Guid second = Guid.CreateVersion7();
        Guid third = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            """
            INSERT INTO payments.PaymentOrders (OrderId, CustomerId, TotalAmount, Currency, PlacedAt)
            VALUES ({0}, NEWID(), 42.10, 'EUR', {4});
            INSERT INTO payments.PaymentIntents
                (OrderId, Status, Amount, Currency, Channel, Reference, CreatedAt, CapturedAmount, CapturedAt)
            VALUES ({0}, 'Captured', 42.10, 'EUR', 'default', 'psp_x', {4}, 42.10, {4});
            INSERT INTO payments.Refunds
                (RefundId, OrderId, Kind, Status, Reason, Reference, Amount, Currency, VoidedAt, SettledAt,
                 FailureReason)
            VALUES
                ({3}, {0}, 'Refund', 'Accepted', N'goods_returned', 'psp_x', 3.00, 'EUR', {7}, NULL, NULL),
                ({1}, {0}, 'Refund', 'Succeeded', N'goodwill', 'psp_x', 10.00, 'EUR', {5}, {6}, NULL),
                ({2}, {0}, 'Refund', 'Failed', N'goodwill', 'psp_x', 5.00, 'EUR', {6}, {7}, N'refund_window_closed');
            """,
            order,
            first,
            second,
            third,
            Placed,
            Cancelled,
            IntentCreated,
            Voided);

        using HttpClient client = Admin();

        PaymentView? view = await client.GetFromJsonAsync<PaymentView>(
            $"/v1/payments/{order}",
            TestContext.Current.CancellationToken);

        view!.Intent!.Status.ShouldBe("Captured");
        view.Refunds.ShouldBe(
        [
            new RefundView(
                first,
                "Refund",
                "Succeeded",
                10m,
                "EUR",
                "goodwill",
                "psp_x",
                Cancelled,
                IntentCreated,
                null),
            new RefundView(
                second,
                "Refund",
                "Failed",
                5m,
                "EUR",
                "goodwill",
                "psp_x",
                IntentCreated,
                Voided,
                "refund_window_closed"),
            new RefundView(third, "Refund", "Accepted", 3m, "EUR", "goods_returned", "psp_x", Voided, null, null)
        ]);
    }

    [Fact]
    public async Task A_placed_order_with_no_command_yet_reads_no_intent()
    {
        // The outer joins, load-bearing because the record exists before any command runs.
        Guid order = Guid.CreateVersion7();
        await SeedAsync(order, authorised: false, refunded: false);

        using HttpClient client = Admin();

        PaymentView? view = await client.GetFromJsonAsync<PaymentView>(
            $"/v1/payments/{order}",
            TestContext.Current.CancellationToken);

        view!.Intent.ShouldBeNull();
        view.Refunds.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_declined_intent_reads_its_reason_and_no_reference()
    {
        // A decline carries a reason and no reference, so a positional swap passes the case above and fails here.
        Guid order = Guid.CreateVersion7();
        await SeedDeclinedAsync(order);

        using HttpClient client = Admin();

        PaymentView? view = await client.GetFromJsonAsync<PaymentView>(
            $"/v1/payments/{order}",
            TestContext.Current.CancellationToken);

        view!.Intent!.Status.ShouldBe("Declined");
        view.Intent.DeclineReason.ShouldBe(DeclineReasons.OrderCancelled);
        view.Intent.Reference.ShouldBeNull();
        view.Refunds.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_answer_names_no_payer()
    {
        // Asserted over the serialised body, since widening the SELECT is all a leak would take.
        Guid order = Guid.CreateVersion7();
        await SeedAsync(order, authorised: true, refunded: false);

        using HttpClient client = Admin();

        string body = await client.GetStringAsync($"/v1/payments/{order}", TestContext.Current.CancellationToken);

        body.ShouldNotContain("customer", Case.Insensitive);
        body.ShouldNotContain("payer", Case.Insensitive);
    }

    [Fact]
    public async Task The_admin_read_shows_the_action_kind_and_never_its_value()
    {
        // ADR-235: the value is the payer's to use, so an operator sees that an action is owed and until when.
        Guid order = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            """
            INSERT INTO payments.PaymentOrders (OrderId, CustomerId, TotalAmount, Currency, PlacedAt)
            VALUES ({0}, NEWID(), 42.10, 'EUR', {1});
            INSERT INTO payments.PaymentIntents
                (OrderId, Status, Amount, Currency, Channel, Reference, ActionKind, ActionValue, ActionExpiresAt,
                 CreatedAt)
            VALUES (
                {0}, 'Pending', 42.10, 'EUR', 'default', 'psp_x', 'redirect', 'https://pay.invalid/secret-path', {3},
                {2});
            """,
            order,
            Placed,
            IntentCreated,
            Voided);

        using HttpClient client = Admin();

        string body = await client.GetStringAsync($"/v1/payments/{order}", TestContext.Current.CancellationToken);
        PaymentView? view = JsonSerializer.Deserialize<PaymentView>(body, JsonSerializerOptions.Web);

        view!.Intent!.Status.ShouldBe("Pending");
        view.Intent.ActionKind.ShouldBe("redirect");
        view.Intent.ActionExpiresAt.ShouldBe(Voided);
        body.ShouldNotContain("secret-path");
        body.ShouldNotContain("pay.invalid");
    }

    [Fact]
    public async Task The_admin_read_shows_money_reported_after_a_cancellation_and_whether_it_went_back()
    {
        // ADR-255: the review a late payment raises is closed against this read.
        Guid order = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            """
            INSERT INTO payments.PaymentOrders (OrderId, CustomerId, TotalAmount, Currency, PlacedAt, CancelledAt)
            VALUES ({0}, NEWID(), 42.10, 'EUR', {1}, {2});
            INSERT INTO payments.PaymentIntents
                (OrderId, Status, Amount, Currency, Channel, Reference, CreatedAt, PaidAfterCancellationReportedAt,
                 PaidAfterCancellationReturnedAt)
            VALUES ({0}, 'Cancelled', 42.10, 'EUR', 'default', 'psp_x', {2}, {2}, {3});
            """,
            order,
            Placed,
            IntentCreated,
            Voided);

        using HttpClient client = Admin();

        PaymentView? view = await client.GetFromJsonAsync<PaymentView>(
            $"/v1/payments/{order}",
            TestContext.Current.CancellationToken);

        view!.Intent!.PaidAfterCancellationAt.ShouldBe(IntentCreated);
        view.Intent.ReturnedAt.ShouldBe(Voided);
    }

    [Fact]
    public async Task The_admin_read_shows_what_was_captured_and_when()
    {
        Guid order = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            """
            INSERT INTO payments.PaymentOrders (OrderId, CustomerId, TotalAmount, Currency, PlacedAt)
            VALUES ({0}, NEWID(), 42.10, 'EUR', {1});
            INSERT INTO payments.PaymentIntents
                (OrderId, Status, Amount, Currency, Channel, Reference, CreatedAt, CapturedAmount, CapturedAt)
            VALUES ({0}, 'Captured', 42.10, 'EUR', 'default', 'psp_x', {2}, 40.00, {3});
            """,
            order,
            Placed,
            IntentCreated,
            Voided);

        using HttpClient client = Admin();

        PaymentView? view = await client.GetFromJsonAsync<PaymentView>(
            $"/v1/payments/{order}",
            TestContext.Current.CancellationToken);

        view!.Intent!.Status.ShouldBe("Captured");
        view.Intent.Amount.ShouldBe(42.10m, "what was held stays beside what was taken");
        view.Intent.CapturedAmount.ShouldBe(40.00m);
        view.Intent.CapturedAt.ShouldBe(Voided);
        view.Intent.CaptureFailedAt.ShouldBeNull();
        view.Intent.CaptureFailureReason.ShouldBeNull();
    }

    [Fact]
    public async Task The_admin_read_shows_a_capture_refused_for_good_and_why()
    {
        // ADR-257: the capture_failed review is closed against this read.
        Guid order = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            """
            INSERT INTO payments.PaymentOrders (OrderId, CustomerId, TotalAmount, Currency, PlacedAt)
            VALUES ({0}, NEWID(), 42.10, 'EUR', {1});
            INSERT INTO payments.PaymentIntents
                (OrderId, Status, Amount, Currency, Channel, Reference, CreatedAt, CaptureFailedAt,
                 CaptureFailureReason)
            VALUES ({0}, 'Authorised', 42.10, 'EUR', 'default', 'psp_x', {2}, {3}, 'capture_expired');
            """,
            order,
            Placed,
            IntentCreated,
            Voided);

        using HttpClient client = Admin();

        PaymentView? view = await client.GetFromJsonAsync<PaymentView>(
            $"/v1/payments/{order}",
            TestContext.Current.CancellationToken);

        view!.Intent!.Status.ShouldBe("Authorised");
        view.Intent.CapturedAmount.ShouldBeNull();
        view.Intent.CapturedAt.ShouldBeNull();
        view.Intent.CaptureFailedAt.ShouldBe(Voided);
        view.Intent.CaptureFailureReason.ShouldBe("capture_expired");
    }

    [Fact]
    public async Task The_admin_read_shows_the_live_attempt_and_the_ones_before_it()
    {
        Guid order = Guid.CreateVersion7();
        Guid refund = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            """
            INSERT INTO payments.PaymentOrders
                (OrderId, CustomerId, TotalAmount, AuthorisationAmount, Currency, PlacedAt, Attempt, EndedAttempt)
            VALUES ({0}, NEWID(), 50, 56, 'EUR', {2}, 3, 2);
            INSERT INTO payments.PaymentIntents
                (OrderId, Sequence, Status, Amount, Currency, Channel, Reference, DeclineReason, CreatedAt)
            VALUES
                ({0}, 1, 'Authorised', 5, 'EUR', 'default', 'psp_1', NULL, {2}),
                ({0}, 0, 'Cancelled', 45, 'EUR', 'default', 'psp_a1', 'repriced', {2}),
                ({0}, -1, 'Cancelled', 48, 'EUR', 'default', 'psp_a2', 'repriced', {2});
            INSERT INTO payments.Refunds
                (RefundId, OrderId, Sequence, Kind, Status, Reason, Reference, Amount, Currency, VoidedAt, SettledAt)
            VALUES ({1}, {0}, -1, 'Refund', 'Succeeded', N'repriced', 'psp_a2', 48, 'EUR', {2}, {2});
            """,
            order,
            refund,
            Placed);
        using HttpClient client = Admin();

        PaymentView waiting = await ReadAsync();
        await fixture.ExecuteAsync(
            """
            INSERT INTO payments.PaymentIntents
                (OrderId, Sequence, Status, Amount, Currency, Channel, Reference, CreatedAt)
            VALUES ({0}, -2, 'Authorised', 56, 'EUR', 'default', 'psp_a3', {1});
            """,
            order,
            IntentCreated);
        PaymentView opened = await ReadAsync();

        waiting.Intent.ShouldBeNull("the third attempt is not open yet");
        IntentView live = opened.Intent.ShouldNotBeNull();
        (live.Reference, live.Sequence, live.Attempt).ShouldBe(("psp_a3", 0, 3));
        foreach (PaymentView view in new[] { waiting, opened })
        {
            // No answer carries a number below zero, which the refund route refuses.
            view.EarlierAttempts.Select(i => (i.Reference, i.Sequence, i.Attempt))
                .ShouldBe([("psp_a1", 0, 1), ("psp_a2", 0, 2)]);
            view.Supplements.ShouldHaveSingleItem().Sequence.ShouldBe(1);
            RefundView returned = view.Refunds.ShouldHaveSingleItem();
            (returned.Sequence, returned.Attempt).ShouldBe((0, 2));
        }

        async Task<PaymentView> ReadAsync() =>
            (await client.GetFromJsonAsync<PaymentView>(
                $"/v1/payments/{order}",
                TestContext.Current.CancellationToken)).ShouldNotBeNull();
    }

    [Fact]
    public async Task A_refund_of_a_sequence_below_zero_is_a_400()
    {
        Guid order = Guid.CreateVersion7();
        await SeedAsync(order, authorised: true, refunded: false);
        using HttpClient client = Admin();

        HttpResponseMessage response = await client.PostAsJsonAsync(
            $"/v1/payments/{order}/refunds",
            new RefundPaymentRequest(Guid.CreateVersion7(), 1m, "EUR", "goodwill", Sequence: -1),
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task An_order_Payments_never_heard_of_reads_404()
    {
        using HttpClient client = Admin();

        HttpResponseMessage response = await client.GetAsync(
            $"/v1/payments/{Guid.CreateVersion7()}",
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Without_the_permission_it_answers_403()
    {
        // Authenticated and unauthorised, the pair §11.3 asks every service to re-validate for itself.
        using HttpClient client = fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, Guid.CreateVersion7().ToString());

        HttpResponseMessage response = await client.GetAsync(
            $"/v1/payments/{Guid.CreateVersion7()}",
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    private HttpClient Admin()
    {
        HttpClient client = fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, Guid.CreateVersion7().ToString());
        client.DefaultRequestHeaders.Add(TestAuthHandler.PermissionsHeader, PaymentsPermissions.Admin);

        return client;
    }

    /// <summary>Seeds the tables directly, since no command reaches a refund without a provider round trip.</summary>
    private Task SeedAsync(Guid order, bool authorised, bool refunded) =>
        fixture.ExecuteAsync(
            """
            INSERT INTO payments.PaymentOrders (OrderId, CustomerId, TotalAmount, Currency, PlacedAt, CancelledAt)
            VALUES ({0}, NEWID(), 42.10, 'EUR', {3}, CASE WHEN {2} = 1 THEN {4} END);
            IF {1} = 1
                INSERT INTO payments.PaymentIntents (OrderId, Status, Amount, Currency, Channel, Reference, CreatedAt)
                VALUES ({0}, 'Authorised', 42.10, 'EUR', 'default', 'psp_x', {5});
            IF {2} = 1
                INSERT INTO payments.Refunds
                    (RefundId, OrderId, Kind, Status, Reason, Reference, Amount, Currency, VoidedAt, SettledAt)
                VALUES ({0}, {0}, 'Void', 'Succeeded', N'order_cancelled', 'psp_x', 42.10, 'EUR', {6}, {6});
            """,
            order,
            authorised ? 1 : 0,
            refunded ? 1 : 0,
            Placed,
            Cancelled,
            IntentCreated,
            Voided);

    /// <summary>A placed order whose intent was declined with ADR-049's own reason, one this service mints.</summary>
    private Task SeedDeclinedAsync(Guid order) =>
        fixture.ExecuteAsync(
            """
            INSERT INTO payments.PaymentOrders (OrderId, CustomerId, TotalAmount, Currency, PlacedAt)
            VALUES ({0}, NEWID(), 42.10, 'EUR', {2});
            INSERT INTO payments.PaymentIntents (OrderId, Status, Amount, Currency, Channel, DeclineReason, CreatedAt)
            VALUES ({0}, 'Declined', 42.10, 'EUR', 'default', {1}, {3});
            """,
            order,
            DeclineReasons.OrderCancelled,
            Placed,
            IntentCreated);
}
