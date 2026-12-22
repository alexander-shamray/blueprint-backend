using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Common.Application;
using Common.Contracts.Receipts.V1;
using Common.Infrastructure.Outbox;
using Common.Infrastructure.Tracing;
using Microsoft.Extensions.DependencyInjection;
using Receipts.Application.Fiscal;
using Receipts.Application.Fiscal.RecordReceiptOutcome;
using Receipts.Application.Orders.RecordOrderPacked;
using Receipts.Application.Orders.RecordPaymentCaptured;
using Receipts.Application.Orders.RecordPaymentRefunded;
using Receipts.Domain.Documents;
using Receipts.Domain.Orders;
using Receipts.Infrastructure.Fiscal;
using Receipts.TestSupport;
using Shouldly;
using WireMock.RequestBuilders;
using Xunit;
using Response = WireMock.ResponseBuilders.Response;

namespace Receipts.Api.Tests;

/// <summary>The issuing worker's passes over the real tables, against the simulator's own answers (ADR-357).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ReceiptIssuerTests(ServiceFixture fixture) : IAsyncLifetime
{
    private readonly Guid _order = Guid.CreateVersion7();

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_sale_receipt_that_is_due_is_issued_and_announced()
    {
        await PaidAsync();
        Guid receipt = await SaleAsync();

        (await fixture.RunIssuingPassAsync()).ShouldBe(1);

        (await ReadAsync(receipt)).ShouldBe($"Issued|fsc-receipt:{receipt}||0");
        (await fixture.ScalarAsync<int>(
                """
                SELECT Value = COUNT(*)
                FROM receipts.Receipts
                WHERE ReceiptId = {0}
                    AND EndedAt IS NOT NULL
                    AND IssuedAt = '2026-12-01T09:00:00+00:00'
                    AND VerificationUrl LIKE 'https://%'
                    AND VerificationCode IS NOT NULL
                """,
                receipt))
            .ShouldBe(1);

        OutboxMessage announced = (await fixture.OutboxAsync()).ShouldHaveSingleItem();
        announced.Lane.ShouldBe(OutboxLane.Broker);
        ReceiptIssued issued = Announced<ReceiptIssued>(announced);
        issued.OrderId.ShouldBe(_order);
        issued.ReceiptId.ShouldBe(receipt);
        issued.Kind.ShouldBe(ReceiptKinds.Sale);
        announced.Payload.ShouldNotContain("fsc-", Case.Insensitive, "the reference stays in this service");

        (await fixture.ProcessOutboxBatchAsync()).ShouldBe(1, "this service's own account may publish it");
        (await fixture.RunIssuingPassAsync()).ShouldBe(0, "an issued receipt is never asked for again");
        Keys().ShouldBe([$"receipt:{receipt}"]);
    }

    [Fact]
    public async Task A_refused_receipt_ends_with_its_reason_and_is_announced_as_failed()
    {
        await PaidAsync("SIM-REFUSED lamp");
        Guid receipt = await SaleAsync();

        (await fixture.RunIssuingPassAsync()).ShouldBe(1);

        (await ReadAsync(receipt)).ShouldBe("Refused||unknown-tax-category|0");
        ReceiptFailed failed = Announced<ReceiptFailed>((await fixture.OutboxAsync()).ShouldHaveSingleItem());
        failed.OrderId.ShouldBe(_order);
        failed.ReceiptId.ShouldBe(receipt);
        failed.Outcome.ShouldBe(ReceiptOutcomes.Refused);

        (await fixture.ProcessOutboxBatchAsync()).ShouldBe(1);
        await MakeDueAsync(receipt);
        (await fixture.RunIssuingPassAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task A_channel_that_is_down_leaves_the_receipt_waiting_behind_a_backoff()
    {
        await PaidAsync("SIM-DOWN lamp");
        Guid receipt = await SaleAsync();

        (await fixture.RunIssuingPassAsync()).ShouldBe(0);

        (await ReadAsync(receipt)).ShouldBe("Pending|||1");
        (await fixture.ScalarAsync<int>(
                """
                SELECT Value = COUNT(*)
                FROM receipts.Receipts
                WHERE ReceiptId = {0}
                    AND LockedUntil IS NULL
                    AND FirstAskedAt IS NOT NULL
                    AND NextAttemptAt > SYSDATETIMEOFFSET()
                """,
                receipt))
            .ShouldBe(1);
        (await fixture.OutboxAsync()).ShouldBeEmpty();

        int asked = fixture.Channel.LogEntries.Count;
        (await fixture.RunIssuingPassAsync()).ShouldBe(0);
        fixture.Channel.LogEntries.Count.ShouldBe(asked, "its next try is not due yet");
    }

    [Fact]
    public async Task A_receipt_the_operator_has_not_issued_yet_is_asked_for_again_under_its_key()
    {
        await PaidAsync("SIM-WAITING lamp");
        Guid receipt = await SaleAsync();
        (await fixture.RunIssuingPassAsync()).ShouldBe(0);

        fixture.Channel
            .Given(Request.Create().WithPath("/v1/receipts").UsingPost())
            .AtPriority(0)
            .RespondWith(
                Response.Create()
                    .WithStatusCode(201)
                    .WithHeader("Content-Type", "application/json")
                    .WithBody("""{"fiscalReference":"late","issuedAt":"2026-12-15T10:00:00Z"}"""));
        await MakeDueAsync(receipt);

        (await fixture.RunIssuingPassAsync()).ShouldBe(1);

        (await ReadAsync(receipt)).ShouldBe("Issued|late||1");
        Keys().ShouldBe([$"receipt:{receipt}", $"receipt:{receipt}"]);
    }

    [Fact]
    public async Task A_receipt_nobody_answered_for_is_given_up_at_the_first_failure_past_its_age()
    {
        await PaidAsync("SIM-DOWN lamp");
        Guid receipt = await SaleAsync();
        (await fixture.RunIssuingPassAsync()).ShouldBe(0);
        await fixture.ExecuteAsync(
            """
            UPDATE receipts.Receipts
            SET FirstAskedAt = DATEADD(day, -2, SYSDATETIMEOFFSET())
            WHERE ReceiptId = {0}
            """,
            receipt);
        await MakeDueAsync(receipt);

        (await fixture.RunIssuingPassAsync()).ShouldBe(0);

        (await ReadAsync(receipt)).ShouldBe("Abandoned|||1");
        Announced<ReceiptFailed>((await fixture.OutboxAsync()).ShouldHaveSingleItem())
            .Outcome.ShouldBe(ReceiptOutcomes.Abandoned);
    }

    [Fact]
    public async Task A_receipt_due_for_longer_than_the_age_is_still_asked_for()
    {
        // As a worker that was stopped for a week finds it: the age is counted from the first try.
        await PaidAsync("SIM-DOWN lamp");
        Guid receipt = await SaleAsync();
        await fixture.ExecuteAsync(
            "UPDATE receipts.Receipts SET DueAt = DATEADD(day, -7, SYSDATETIMEOFFSET()) WHERE ReceiptId = {0}",
            receipt);

        (await fixture.RunIssuingPassAsync()).ShouldBe(0);

        (await ReadAsync(receipt)).ShouldBe("Pending|||1");
    }

    [Fact]
    public async Task A_refund_receipt_waits_for_its_sales_and_then_names_it()
    {
        await PaidAsync();
        await RefundedAsync(5m);
        Guid sale = await SaleAsync();

        (await fixture.RunIssuingPassAsync()).ShouldBe(1);
        Keys().ShouldBe([$"receipt:{sale}"], "the refund's has nothing to name until the sale's is issued");

        (await fixture.RunIssuingPassAsync()).ShouldBe(1);

        using JsonDocument body = JsonDocument.Parse(fixture.Channel.LogEntries[^1].RequestMessage!.Body!);
        body.RootElement.GetProperty("kind").GetString().ShouldBe("refund");
        body.RootElement.GetProperty("saleReference").GetString().ShouldBe($"fsc-receipt:{sale}");
        body.RootElement.GetProperty("content").ValueKind.ShouldBe(JsonValueKind.Null);
        (await CountAsync("Issued")).ShouldBe(2);
    }

    [Fact]
    public async Task A_refund_receipt_of_a_sale_that_failed_waits()
    {
        await PaidAsync("SIM-REFUSED lamp");
        await RefundedAsync(90m);
        (await fixture.RunIssuingPassAsync()).ShouldBe(1);

        (await fixture.RunIssuingPassAsync()).ShouldBe(0);

        (await CountAsync("Pending")).ShouldBe(1);
    }

    [Fact]
    public async Task A_refund_by_amount_the_channel_cannot_issue_fails_and_one_of_the_whole_is_stated_by_line()
    {
        await PaidAsync();
        await RefundedAsync(3.13m);
        await RefundedAsync(90m);
        (await fixture.RunIssuingPassAsync()).ShouldBe(1);

        (await fixture.RunIssuingPassAsync()).ShouldBe(2);

        (await fixture.ScalarAsync<string>(
                "SELECT Value = RefusalReason FROM receipts.Receipts WHERE OrderId = {0} AND Amount = {1}",
                _order,
                3.13m))
            .ShouldBe("refund-by-amount");
        (await fixture.ScalarAsync<int>(
                """
                SELECT Value = COUNT(*)
                FROM receipts.Receipts
                WHERE OrderId = {0}
                    AND Kind = 'Refund'
                    AND Amount = 90
                    AND State = 'Issued'
                """,
                _order))
            .ShouldBe(1);
    }

    [Fact]
    public async Task A_refund_that_names_a_line_is_issued_where_the_same_one_by_amount_is_refused()
    {
        await PaidAsync();
        await RefundedAsync(3.13m, new RefundLine(await LineAsync(), 0.05m, 3.13m));
        (await fixture.RunIssuingPassAsync()).ShouldBe(1);

        (await fixture.RunIssuingPassAsync()).ShouldBe(1);

        (await CountAsync("Issued")).ShouldBe(2);
        using JsonDocument body = JsonDocument.Parse(fixture.Channel.LogEntries[^1].RequestMessage!.Body!);
        body.RootElement.GetProperty("refundedLines").EnumerateArray().ShouldHaveSingleItem()
            .GetProperty("amountMinor").GetInt64().ShouldBe(313);
    }

    [Fact]
    public async Task A_refund_that_names_a_line_nobody_packed_is_refused_unasked()
    {
        await PaidAsync();
        await RefundedAsync(5m, new RefundLine(Guid.CreateVersion7(), 1m, 5m));
        (await fixture.RunIssuingPassAsync()).ShouldBe(1);
        Guid sale = await SaleAsync();

        (await fixture.RunIssuingPassAsync()).ShouldBe(1);

        (await fixture.ScalarAsync<string>(
                "SELECT Value = RefusalReason FROM receipts.Receipts WHERE OrderId = {0} AND Kind = 'Refund'",
                _order))
            .ShouldBe(ReceiptRefusals.LineNotPacked);
        Keys().ShouldBe([$"receipt:{sale}"]);
        Announced<ReceiptFailed>((await fixture.OutboxAsync()).Single(m => m.Payload.Contains("refused")))
            .Outcome.ShouldBe(ReceiptOutcomes.Refused);
    }

    [Fact]
    public async Task A_sale_goes_to_its_payment_channels_fiscal_channel_and_its_refund_follows_it()
    {
        SecondIssues();
        await PaidAsync(channel: ReceiptsApiFactory.SecondsPaymentChannel);
        Guid sale = await SaleAsync();

        (await fixture.RunIssuingPassAsync()).ShouldBe(1);
        (await GivenToAsync(sale)).ShouldBe(ReceiptsApiFactory.SecondFiscalChannel);

        // A channel of its own that maps elsewhere, which the sale's outranks.
        await RefundedAsync(5m, channel: "card");
        (await fixture.RunIssuingPassAsync()).ShouldBe(1);

        Paths().ShouldBe(["/second/v1/receipts", "/second/v1/receipts"]);
        (await CountAsync("Issued")).ShouldBe(2);
    }

    [Fact]
    public async Task A_sale_paid_on_channels_of_two_fiscal_channels_is_refused_unasked()
    {
        await SendAsync(new RecordOrderPackedCommand(_order, FiscalSamples.Content(), FiscalSamples.At));
        await SendAsync(new RecordPaymentCapturedCommand(_order, "pay-1", 60m, "EUR", FiscalSamples.At, "card"));
        await SendAsync(new RecordPaymentCapturedCommand(
            _order,
            "pay-2",
            30m,
            "EUR",
            FiscalSamples.At,
            ReceiptsApiFactory.SecondsPaymentChannel));
        Guid sale = await SaleAsync();

        (await fixture.RunIssuingPassAsync()).ShouldBe(1);

        (await ReadAsync(sale)).ShouldBe($"Refused||{ReceiptRefusals.PaymentsApart}|0");
        fixture.Channel.LogEntries.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(FiscalRoutes.Default, "Issued")]
    [InlineData("gone", "Pending")]
    public async Task A_receipt_once_given_to_a_channel_is_asked_of_no_other(string channel, string state)
    {
        // The payment's channel maps to the second, as after a change of the map or of the channels.
        SecondIssues();
        await PaidAsync(channel: ReceiptsApiFactory.SecondsPaymentChannel);
        Guid sale = await SaleAsync();
        await fixture.ExecuteAsync(
            "UPDATE receipts.Receipts SET FiscalChannel = {1} WHERE ReceiptId = {0}",
            sale,
            channel);

        await fixture.RunIssuingPassAsync();

        (await CountAsync(state)).ShouldBe(1);
        Paths().ShouldNotContain("/second/v1/receipts");
        (await GivenToAsync(sale)).ShouldBe(channel);
    }

    [Fact]
    public async Task An_answer_that_outlived_its_lease_changes_nothing()
    {
        await PaidAsync();
        ReceiptClaims claims = fixture.Factory.Services.GetRequiredService<ReceiptClaims>();
        ReceiptWork held = (await claims.ClaimAsync(TestContext.Current.CancellationToken)).ShouldHaveSingleItem();
        (await claims.ClaimAsync(TestContext.Current.CancellationToken)).ShouldBeEmpty("the row is leased");
        await fixture.ExecuteAsync(
            "UPDATE receipts.Receipts SET LockedUntil = DATEADD(second, 1, LockedUntil) WHERE ReceiptId = {0}",
            held.ReceiptId);

        Result recorded = await SendAsync(new RecordReceiptOutcomeCommand(
            new ReceiptId(held.ReceiptId),
            held.LockedUntil,
            new FiscalAnswer.Refused("closed")));
        await claims.BackOffAsync(held, TestContext.Current.CancellationToken);

        recorded.Error.ShouldBe(ReceiptErrors.NotLeased);
        (await ReadAsync(held.ReceiptId)).ShouldBe("Pending|||0");
        (await fixture.OutboxAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_receipt_is_asked_for_and_announced_in_the_trace_that_made_it_due()
    {
        ConcurrentQueue<Activity> stopped = new();
        using ActivityListener listener = new()
        {
            ShouldListenTo = source => source.Name is "Request" or StagedTrace.ClaimSourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = stopped.Enqueue
        };
        ActivitySource.AddActivityListener(listener);
        using ActivitySource requests = new("Request");
        ActivityTraceId paying;
        using (Activity request = requests.StartActivity("request").ShouldNotBeNull())
        {
            paying = request.TraceId;
            await PaidAsync();
        }

        Guid receipt = await SaleAsync();
        (await fixture.RunIssuingPassAsync()).ShouldBe(1);

        // By the receipt, since the listener hears every claimed pass in the process.
        Activity pass = stopped.Single(a => Equals(a.GetTagItem("receipts.receipt.id"), receipt));
        pass.TraceId.ShouldBe(paying);
        pass.ParentSpanId.ShouldNotBe(default, "the pass is restored as a child, not started as a root");
        (await fixture.OutboxAsync()).ShouldHaveSingleItem()
            .TraceParent.ShouldNotBeNull()
            .ShouldContain(paying.ToHexString());
    }

    [Fact]
    public async Task Two_passes_at_once_ask_for_each_receipt_once()
    {
        for (int i = 0; i < ReceiptClaims.BatchSize * 2; i++)
            await PaidAsync(order: Guid.CreateVersion7());

        int[] answered = await Task.WhenAll(fixture.RunIssuingPassAsync(), fixture.RunIssuingPassAsync());

        // READPAST may hand one pass fewer rows than it could take, and never hands two the same one.
        Keys().ShouldNotBeEmpty();
        answered.Sum().ShouldBe(Keys().Length);
        Keys().Distinct().Count().ShouldBe(Keys().Length);
    }

    private string[] Keys() =>
        [.. fixture.Channel.LogEntries.Select(e => e.RequestMessage!.Headers!["Idempotency-Key"].Single())];

    private string[] Paths() => [.. fixture.Channel.LogEntries.Select(e => e.RequestMessage!.AbsolutePath)];

    private void SecondIssues() =>
        fixture.Channel
            .Given(Request.Create().WithPath("/second/v1/receipts").UsingPost())
            .RespondWith(
                Response.Create()
                    .WithStatusCode(201)
                    .WithHeader("Content-Type", "application/json")
                    .WithBody("""{"fiscalReference":"second","issuedAt":"2026-12-15T10:00:00Z"}"""));

    private Task<string> GivenToAsync(Guid receipt) =>
        fixture.ScalarAsync<string>(
            "SELECT Value = FiscalChannel FROM receipts.Receipts WHERE ReceiptId = {0}",
            receipt);

    private Task<Guid> LineAsync() =>
        fixture.ScalarAsync<Guid>("SELECT Value = LineId FROM receipts.OrderLines WHERE OrderId = {0}", _order);

    private T Announced<T>(OutboxMessage row)
    {
        fixture.MessageTypes.Resolve(row.MessageType).ShouldBe(typeof(T));
        return JsonSerializer.Deserialize<T>(row.Payload, fixture.OutboxJson.Options)!;
    }

    private Task<string> ReadAsync(Guid receipt) =>
        fixture.ScalarAsync<string>(
            """
            SELECT Value = CONCAT(State, '|', FiscalReference, '|', RefusalReason, '|', Attempts)
            FROM receipts.Receipts
            WHERE ReceiptId = {0}
            """,
            receipt);

    private Task<int> CountAsync(string state) =>
        fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM receipts.Receipts WHERE OrderId = {0} AND State = {1}",
            _order,
            state);

    private Task<Guid> SaleAsync() =>
        fixture.ScalarAsync<Guid>(
            "SELECT Value = ReceiptId FROM receipts.Receipts WHERE OrderId = {0} AND Kind = 'Sale'",
            _order);

    private Task MakeDueAsync(Guid receipt) =>
        fixture.ExecuteAsync(
            "UPDATE receipts.Receipts SET NextAttemptAt = SYSDATETIMEOFFSET() WHERE ReceiptId = {0}",
            receipt);

    private async Task PaidAsync(string product = "Apples", Guid? order = null, string? channel = null)
    {
        Guid id = order ?? _order;
        (await SendAsync(new RecordOrderPackedCommand(id, FiscalSamples.Content(product), FiscalSamples.At)))
            .IsSuccess.ShouldBeTrue();
        (await SendAsync(new RecordPaymentCapturedCommand(
                id,
                FiscalSamples.Payment,
                90m,
                "EUR",
                FiscalSamples.At,
                channel)))
            .IsSuccess.ShouldBeTrue();
    }

    private async Task RefundedAsync(decimal amount, RefundLine? line = null, string? channel = null) =>
        (await SendAsync(new RecordPaymentRefundedCommand(
                _order,
                Guid.CreateVersion7(),
                FiscalSamples.Payment,
                amount,
                "EUR",
                FiscalSamples.At,
                channel,
                line is null ? null : [line])))
            .IsSuccess.ShouldBeTrue();

    private async Task<Result> SendAsync(ICommand<Result> command)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        return await scope.ServiceProvider
            .GetRequiredService<IDispatcher>()
            .SendAsync(command, TestContext.Current.CancellationToken);
    }
}
