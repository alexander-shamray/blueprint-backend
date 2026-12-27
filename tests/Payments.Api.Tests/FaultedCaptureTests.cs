using System.Net;
using System.Text.Json;
using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Shipping.V1;
using Common.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Payments.Application;
using Payments.Application.Intents.CapturePayment;
using Payments.Application.Orders.RecordOrderAmended;
using Payments.Application.Orders.RecordOrderCancelled;
using Payments.Application.Provider;
using Payments.Application.Refunds.AskSavedRefund;
using Payments.Application.Refunds.RefundPayment;
using Payments.TestSupport;
using PspSimulator;
using Shouldly;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using Xunit;
using Response = WireMock.ResponseBuilders.Response;

namespace Payments.Api.Tests;

/// <summary>A whole-hold capture whose unit faulted (ADR-322), or whose return was not answered (ADR-406).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class FaultedCaptureTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();

        fixture.Provider
            .Given(Request.Create().WithPath("/v2/capabilities").UsingGet())
            .AtPriority(0)
            .RespondWith(Response.Create()
                .WithStatusCode(200)
                .WithHeader("Content-Type", "application/json")
                .WithBody(
                    "{\"holdBeforeCapture\":true,\"partialCapture\":false,\"partialRefund\":true,\"void\":true," +
                    "\"readByKey\":true}"));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_despatch_delivered_again_returns_what_a_faulted_whole_capture_kept_above_the_total_once()
    {
        Guid order = await SeedAsync("psp_fault_a", total: 39.60m, revision: 2);
        await FaultAtTheRefundAsync(order);
        (await RefundsAsync(order)).ShouldBe("0:2.50:Accepted", "the capture's own unit saved it (ADR-406)");
        await ReportCapturedAsync("psp_fault_a", 4210);

        await DespatchAsync(order);
        await DespatchAsync(order);

        (await RefundsAsync(order)).ShouldBe("0:2.50:Succeeded");
        RefundCalls().Distinct().ShouldHaveSingleItem("the fault's own refund is replayed, key and amount alike");
        RefundCalls().Count.ShouldBe(2, "the faulted call and one by the next delivery");
        Calls("/capture").ShouldBe(1);
    }

    [Fact]
    public async Task A_refund_made_by_a_unit_that_never_committed_is_replayed_and_recorded()
    {
        Guid order = await SeedAsync("psp_fault_b", total: 39.60m, revision: 2);
        await DespatchAsync(order);

        // As a commit that failed on every retry leaves them: the provider has both and the service neither.
        await fixture.ExecuteAsync(
            """
            DELETE FROM payments.Refunds WHERE OrderId = {0};
            UPDATE payments.PaymentIntents
            SET Status = 'Authorised', CapturedAmount = NULL, CapturedAt = NULL
            WHERE OrderId = {0};
            """,
            order);

        await ReportCapturedAsync("psp_fault_b", 4210);
        await DespatchAsync(order);

        (await RefundsAsync(order)).ShouldBe("0:2.50:Succeeded");
        RefundCalls().Distinct().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task The_first_payment_returns_its_own_excess_before_a_supplement_still_held_is_taken()
    {
        Guid order = await SeedAsync("psp_fault_c", total: 39.60m, revision: 2);
        await SeedSupplementAsync(order, "psp_fault_d");
        await FaultAtTheRefundAsync(order);
        await ReportCapturedAsync("psp_fault_c", 4210);

        await DespatchAsync(order);

        (await RefundsAsync(order)).ShouldBe("0:7.70:Succeeded");
        (await KeptAsync(order)).ShouldBe(39.60m);
        RefundCalls().Distinct().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_refund_the_provider_refuses_as_another_faults_once_a_supplement_still_held_is_taken()
    {
        Guid order = await SeedAsync("psp_fault_l", total: 39.60m, revision: 2);
        await SeedSupplementAsync(order, "psp_fault_m");
        await ReportCapturedAsync("psp_fault_l", 4210);

        // As the provider answers a key the faulted unit used for another amount.
        fixture.Provider
            .Given(Request.Create().WithPath("/v2/payments/psp_fault_l/refunds").UsingPost())
            .AtPriority(0)
            .RespondWith(Response.Create().WithStatusCode(409));

        await Should.ThrowAsync<PaymentMismatchException>(() => DespatchAsync(order));

        // The refused refund keeps its row, so nothing else gives its amount back a second time.
        (await RefundsAsync(order)).ShouldBe("0:7.70:Accepted");
        (await fixture.ScalarAsync<string>(
            "SELECT Value = Status FROM payments.PaymentIntents WHERE Reference = {0}",
            "psp_fault_m")).ShouldBe("Captured");
    }

    [Fact]
    public async Task A_return_the_provider_made_and_nobody_recorded_is_replayed_after_another_refund()
    {
        Guid order = await SeedAsync("psp_fault_n", total: 39.60m, revision: 2);
        await DespatchAsync(order);

        // As a commit that failed on every retry leaves it: the provider made the refund and its row still waits.
        await fixture.ExecuteAsync(
            """
            UPDATE payments.Refunds SET Status = 'Accepted', SettledAt = NULL, AwaitsAnswer = 1 WHERE OrderId = {0};
            """,
            order);
        await SeedSupplementAsync(order, "psp_fault_o");
        await RecordRefundAsync(order, "psp_fault_n", 1.00m);

        await DespatchAsync(order);

        (await RefundsAsync(order)).ShouldBe("0:1.00:Succeeded,0:2.50:Succeeded,1:4.20:Succeeded");
        (await KeptAsync(order)).ShouldBe(39.60m);
        RefundCalls().Distinct().Count().ShouldBe(2, "the first payment's is replayed, key and amount alike");
        RefundCalls().Count.ShouldBe(3);
    }

    [Fact]
    public async Task An_amendments_refund_whose_answer_was_lost_goes_back_once_when_the_order_changes_again()
    {
        Guid order = await SeedAsync("psp_fault_p", total: 42.10m, revision: 1);
        await DespatchAsync(order);
        await AmendAsync(order, 2, 40.00m, units: 1);
        (await RefundsAsync(order)).ShouldBe("0:2.10:Accepted");

        await AmendAsync(order, 3, 38.00m);
        await AmendAsync(order, 2, 40.00m);

        (await RefundsAsync(order)).ShouldBe("0:2.00:Succeeded,0:2.10:Succeeded");
        RefundCalls().Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_supplement_captured_whole_returns_its_excess_when_the_despatch_comes_again()
    {
        // The total is below the supplement alone, so the first payment owes all of itself and the supplement 1.20.
        Guid order = await SeedAsync("psp_fault_e", total: 4.00m, revision: 2);
        await SeedSupplementAsync(order, "psp_fault_f");
        await fixture.ExecuteAsync(
            """
            UPDATE payments.PaymentIntents
            SET Status = 'Captured', CapturedAmount = Amount, CapturedAt = SYSDATETIMEOFFSET()
            WHERE OrderId = {0};
            """,
            order);

        await DespatchAsync(order);
        await DespatchAsync(order);

        (await RefundsAsync(order)).ShouldBe("0:42.10:Succeeded,1:1.20:Succeeded");
        (await KeptAsync(order)).ShouldBe(4.00m);
    }

    [Fact]
    public async Task An_amendment_part_way_through_its_payments_is_left_to_finish_them()
    {
        // The amendment's first unit returned the supplement, and the first payment's part is its next unit's.
        Guid order = await SeedAsync("psp_fault_g", total: 47.30m, revision: 1);
        await SeedSupplementAsync(order, "psp_fault_h");
        await DespatchAsync(order);
        await AmendAsync(order, 2, 30.00m, units: 1);

        await DespatchAsync(order);
        (await RefundsAsync(order)).ShouldBe("1:5.20:Succeeded");

        await AmendAsync(order, 2, 30.00m);
        (await RefundsAsync(order)).ShouldBe("0:12.10:Succeeded,1:5.20:Succeeded");
    }

    [Fact]
    public async Task A_capture_within_the_total_and_one_of_an_order_never_amended_return_nothing()
    {
        Guid within = await SeedAsync("psp_fault_i", total: 42.10m, revision: 2);
        Guid unamended = await SeedAsync("psp_fault_j", total: 39.60m, revision: null);
        await ReportCapturedAsync("psp_fault_i", 4210);
        await ReportCapturedAsync("psp_fault_j", 4210);

        await DespatchAsync(within);
        await DespatchAsync(unamended);

        Calls("/refunds").ShouldBe(0);
    }

    [Fact]
    public async Task A_cancelled_orders_capture_is_left_to_its_cancellation()
    {
        Guid order = await SeedAsync("psp_fault_k", total: 39.60m, revision: 2);
        await ReportCapturedAsync("psp_fault_k", 4210);
        await CancelAsync(order);

        await DespatchAsync(order);

        (await RefundsAsync(order)).ShouldBe("0:42.10:Succeeded");
    }

    [Fact]
    public async Task A_cancellations_refund_left_unanswered_holds_its_amount_and_goes_back_whole_on_the_retry()
    {
        Guid order = await SeedAsync("psp_fault_q", total: 42.10m, revision: null);
        await ReportCapturedAsync("psp_fault_q", 4210);
        RefuseARefundOnce(order);
        await Should.ThrowAsync<PaymentMismatchException>(() => CancelAsync(order));
        (await RefundsAsync(order)).ShouldBe("0:42.10:Accepted");

        (await RefundAsync(order, 10m)).Error.ShouldBe(RefundErrors.AboveRefundable, "the saved row holds it all");
        await CancelAsync(order);

        (await RefundsAsync(order)).ShouldBe("0:42.10:Succeeded");
        RefundCalls().Distinct().ShouldHaveSingleItem("the retry repeats the id and the amount");
        RefundCalls().Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_cancellations_refund_goes_back_though_a_supplements_void_is_refused()
    {
        Guid order = await SeedAsync("psp_fault_r", total: 42.10m, revision: null);
        await SeedSupplementAsync(order, "psp_fault_s");
        await ReportCapturedAsync("psp_fault_r", 4210);
        fixture.Provider
            .Given(Request.Create().WithPath("/v2/payments/psp_fault_s/void").UsingPost())
            .AtPriority(0)
            .RespondWith(Response.Create().WithStatusCode(409));

        await Should.ThrowAsync<PaymentMismatchException>(() => CancelAsync(order));

        (await RefundsAsync(order)).ShouldBe("0:42.10:Succeeded", "the void's unit left nothing behind it");
        (await fixture.ScalarAsync<string>(
            "SELECT Value = Status FROM payments.PaymentIntents WHERE Reference = {0}",
            "psp_fault_s")).ShouldBe("Authorised");
    }

    /// <summary>A person's refund, through the host's own pipeline.</summary>
    private async Task<Result> RefundAsync(Guid order, decimal amount)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        return await scope.ServiceProvider
            .GetRequiredService<IDispatcher>()
            .SendAsync(new RefundPaymentCommand(order, Guid.CreateVersion7(), amount, "EUR", "goodwill"), Ct);
    }

    /// <summary>A despatch whose capture was saved and whose refund the provider refused once.</summary>
    private async Task FaultAtTheRefundAsync(Guid order)
    {
        RefuseARefundOnce(order);

        await Should.ThrowAsync<PaymentMismatchException>(() => DespatchAsync(order));
        (await fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM payments.PaymentIntents WHERE OrderId = {0} AND Status = 'Captured'",
            order)).ShouldBeGreaterThan(0);
    }

    private void RefuseARefundOnce(Guid order)
    {
        // Once: the scenario's next state matches no mapping here, so the simulator's own answers after it.
        fixture.Provider
            .Given(Request.Create().WithPath("/v2/payments/*/refunds").UsingPost())
            .AtPriority(0)
            .InScenario($"fault-{order}")
            .WillSetStateTo("faulted")
            .RespondWith(Response.Create().WithStatusCode(409));
    }

    private async Task ReportCapturedAsync(string reference, long amountMinor)
    {
        using HttpClient client = fixture.Factory.CreateClient();
        using HttpRequestMessage request = NotificationSigner.Request(
            PaymentsApiFactory.Channel,
            PaymentsApiFactory.LocalNotificationSecret,
            NotificationSigner.Body($"evt_{reference}", reference, ProviderNotification.Captured, amountMinor));
        using HttpResponseMessage response = await client.SendAsync(request, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await fixture.ScalarAsync<string>(
            "SELECT Value = Status FROM payments.PaymentIntents WHERE Reference = {0}",
            reference)).ShouldBe("Captured");
    }

    private async Task DespatchAsync(Guid order)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        await new ShipmentDispatchedHandler(
                scope.ServiceProvider.GetRequiredService<IDispatcher>(),
                NullLogger<ShipmentDispatchedHandler>.Instance)
            .HandleAsync(
                new ShipmentDispatched
                {
                    MessageId = Guid.CreateVersion7(),
                    CorrelationId = order,
                    OccurredAt = DateTimeOffset.UtcNow,
                    OrderId = order,
                    TrackingNumber = "TRK-1"
                },
                Ct);
    }

    /// <summary>The amendment as its consumer dispatches it, or a number of its deciding units alone.</summary>
    private async Task AmendAsync(Guid order, int revision, decimal total, int units = int.MaxValue)
    {
        RecordOrderAmendedCommand amended = new(order, revision, total, "EUR", null);
        AmendedReturn? next = await SendAmendedAsync(amended);

        for (int unit = 1; next is not null && unit < units; unit++)
            next = await SendAmendedAsync(amended with { Next = next });

        while (units == int.MaxValue && await AskSavedAsync(order))
        {
        }
    }

    private async Task<bool> AskSavedAsync(Guid order)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        AskSavedRefundCommand ask = new(order, []);

        return (await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(ask, Ct)).Value is not null;
    }

    private async Task<AmendedReturn?> SendAmendedAsync(RecordOrderAmendedCommand command)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        return (await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(command, Ct)).Value;
    }

    private async Task CancelAsync(Guid order)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        await new OrderCancelledHandler(scope.ServiceProvider.GetRequiredService<IDispatcher>()).HandleAsync(
            new OrderCancelled
            {
                MessageId = Guid.CreateVersion7(),
                CorrelationId = order,
                OccurredAt = DateTimeOffset.UtcNow,
                OrderId = order,
                CustomerId = Guid.CreateVersion7(),
                Reason = CancelReasons.CustomerRequest
            },
            Ct);
    }

    private int Calls(string suffix) =>
        fixture.Provider.LogEntries.Count(e => e.RequestMessage!.Path!.EndsWith(suffix, StringComparison.Ordinal));

    /// <summary>Each refund call's idempotency key and amount, which a replay repeats.</summary>
    private List<string> RefundCalls() =>
    [
        .. fixture.Provider.LogEntries
            .Where(e => e.RequestMessage!.Path!.EndsWith("/refunds", StringComparison.Ordinal))
            .Select(e =>
            {
                using JsonDocument body = JsonDocument.Parse(e.RequestMessage!.Body!);

                return $"{e.RequestMessage.Headers!["Idempotency-Key"].Single()} " +
                    body.RootElement.GetProperty("amountMinor").GetInt64();
            })
    ];

    /// <summary>The order's refunds, each as its payment's sequence, its amount and its status.</summary>
    private Task<string?> RefundsAsync(Guid order) =>
        fixture.ScalarAsync<string?>(
            """
            SELECT Value = STRING_AGG(CONCAT(Sequence, ':', CONVERT(decimal(19, 2), Amount), ':', Status), ',')
                WITHIN GROUP (ORDER BY Sequence, Amount)
            FROM payments.Refunds WHERE OrderId = {0}
            """,
            order);

    /// <summary>A refund an operator made of the first payment and the provider settled.</summary>
    private Task RecordRefundAsync(Guid order, string reference, decimal amount) =>
        fixture.ExecuteAsync(
            """
            INSERT INTO payments.Refunds
                (RefundId, OrderId, Kind, Status, Reason, Reference, Amount, Currency, VoidedAt, SettledAt)
            VALUES
                (NEWID(), {0}, 'Refund', 'Succeeded', N'goodwill', {1}, {2}, 'EUR',
                    SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET());
            """,
            order,
            reference,
            amount);

    private Task<decimal> KeptAsync(Guid order) =>
        fixture.ScalarAsync<decimal>(
            """
            SELECT Value =
                (SELECT SUM(CapturedAmount) FROM payments.PaymentIntents WHERE OrderId = {0}) -
                (SELECT SUM(Amount) FROM payments.Refunds WHERE OrderId = {0})
            """,
            order);

    /// <summary>An order holding 42.10 whose total and revision are as its amendment left them.</summary>
    private async Task<Guid> SeedAsync(string reference, decimal total, int? revision)
    {
        Guid order = Guid.CreateVersion7();

        await fixture.ExecuteAsync(
            """
            INSERT INTO payments.PaymentOrders (OrderId, CustomerId, TotalAmount, Currency, PlacedAt)
            VALUES ({0}, {1}, {3}, 'EUR', SYSDATETIMEOFFSET());
            INSERT INTO payments.PaymentIntents (OrderId, Status, Amount, Currency, Channel, Reference, CreatedAt)
            VALUES ({0}, 'Authorised', 42.10, 'EUR', 'default', {2}, SYSDATETIMEOFFSET());
            """,
            order,
            Guid.CreateVersion7(),
            reference,
            total);

        if (revision is { } amended)
        {
            await fixture.ExecuteAsync(
                "UPDATE payments.PaymentOrders SET Revision = {1} WHERE OrderId = {0}",
                order,
                amended);
        }

        return order;
    }

    /// <summary>A supplement of 5.20 held beside the first payment, applied by the order's first amendment.</summary>
    private Task SeedSupplementAsync(Guid order, string reference) =>
        fixture.ExecuteAsync(
            """
            INSERT INTO payments.PaymentSupplements (OrderId, Sequence, Amount, Currency, AppliedRevision)
            VALUES ({0}, 1, 5.20, 'EUR', 1);
            INSERT INTO payments.PaymentIntents
                (OrderId, Sequence, Status, Amount, Currency, Channel, Reference, CreatedAt)
            VALUES ({0}, 1, 'Authorised', 5.20, 'EUR', 'default', {1}, SYSDATETIMEOFFSET());
            """,
            order,
            reference);
}
