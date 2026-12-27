using Common.Application;
using Microsoft.Extensions.DependencyInjection;
using Receipts.Application.Orders.RecordOrderCancelled;
using Receipts.Application.Orders.RecordOrderPacked;
using Receipts.Application.Orders.RecordPaymentCaptured;
using Receipts.Application.Orders.RecordPaymentRefunded;
using Receipts.Domain.Orders;
using Receipts.Infrastructure.Retention;
using Receipts.TestSupport;
using Shouldly;
using Xunit;

namespace Receipts.Api.Tests;

/// <summary>ADR-053's window over the real tables, against <c>InventedReceiptRetention</c>'s days.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ReceiptsRetentionTests(ServiceFixture fixture) : IAsyncLifetime
{
    private const int Past = 38;
    private const int Inside = 36;

    private static readonly string[] Tables =
    [
        "Orders",
        "OrderLines",
        "OrderCharges",
        "OrderCaptures",
        "OrderRefunds",
        "OrderRefundLines",
        "Receipts",
        "ReceiptPayments"
    ];

    private readonly Guid _order = Guid.CreateVersion7();

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task An_order_past_the_window_goes_with_everything_kept_about_it()
    {
        await PaidAsync(_order);
        Guid line = await fixture.ScalarAsync<Guid>("SELECT Value = LineId FROM receipts.OrderLines");
        await RefundedAsync(5m, new RefundLine(line, 0.25m, 5m));
        (await fixture.RunIssuingPassAsync()).ShouldBe(1);
        (await fixture.RunIssuingPassAsync()).ShouldBe(1, "the refund's follows its sale's");
        await AgeAsync(Past, Past);

        // The samples state a charge and a line or the loop below proves nothing of that table.
        foreach (string table in Tables)
            (await RowsAsync(table)).ShouldBeGreaterThan(0, table);

        (await fixture.PurgeReceiptsAsync()).ShouldBe((1, 2));

        foreach (string table in Tables)
            (await RowsAsync(table)).ShouldBe(0, table);
    }

    [Theory]
    [InlineData(Inside, Inside)]
    [InlineData(Past, Inside)]
    [InlineData(Inside, Past)]
    public async Task An_order_is_kept_until_its_last_event_and_its_last_receipt_are_both_past(int lastEvent, int ended)
    {
        await PaidAsync(_order);
        (await fixture.RunIssuingPassAsync()).ShouldBe(1);
        await AgeAsync(lastEvent, ended);

        (await fixture.PurgeReceiptsAsync()).ShouldBe((0, 0));

        (await RowsAsync("Orders")).ShouldBe(1);
        (await RowsAsync("Receipts")).ShouldBe(1);
    }

    [Fact]
    public async Task An_order_that_is_owed_a_receipt_is_kept_however_old()
    {
        await PaidAsync(_order, "SIM-REFUSED lamp");
        await RefundedAsync(5m);
        (await fixture.RunIssuingPassAsync()).ShouldBe(1);
        await AgeAsync(Past * 10, Past * 10);

        (await fixture.PurgeReceiptsAsync()).ShouldBe((0, 0), "the refund's still waits for the sale's");
    }

    [Fact]
    public async Task An_order_no_receipt_was_ever_due_for_goes_on_the_same_window()
    {
        await SendAsync(new RecordOrderCancelledCommand(_order, FiscalSamples.At));
        await AgeAsync(Past, Past);

        (await fixture.PurgeReceiptsAsync()).ShouldBe((1, 0));
    }

    [Fact]
    public async Task A_backlog_larger_than_one_batch_drains_within_the_pass_and_spares_what_is_not_expired()
    {
        const int backlog = ReceiptsRetentionService.BatchSize + 100;
        await fixture.ExecuteAsync(
            $"""
            INSERT INTO receipts.Orders (OrderId, LastEventAt)
            SELECT TOP ({backlog}) NEWID(), DATEADD(day, -{Past}, SYSDATETIMEOFFSET())
            FROM sys.all_columns
            """);
        await PaidAsync(_order);

        (await fixture.PurgeReceiptsAsync()).ShouldBe((backlog, 0));

        (await RowsAsync("Orders")).ShouldBe(1);
    }

    private Task AgeAsync(int lastEvent, int ended) =>
        fixture.ExecuteAsync(
            """
            UPDATE receipts.Orders SET LastEventAt = DATEADD(day, -{0}, SYSDATETIMEOFFSET());
            UPDATE receipts.Receipts SET EndedAt = DATEADD(day, -{1}, SYSDATETIMEOFFSET()) WHERE EndedAt IS NOT NULL;
            """,
            lastEvent,
            ended);

    private Task<int> RowsAsync(string table) =>
        fixture.ScalarAsync<int>($"SELECT Value = COUNT(*) FROM receipts.{table}");

    private async Task PaidAsync(Guid order, string product = "Apples")
    {
        await SendAsync(new RecordOrderPackedCommand(order, FiscalSamples.Content(product), FiscalSamples.At));
        await SendAsync(new RecordPaymentCapturedCommand(order, FiscalSamples.Payment, 90m, "EUR", FiscalSamples.At));
    }

    private Task RefundedAsync(decimal amount, RefundLine? line = null) =>
        SendAsync(new RecordPaymentRefundedCommand(
            _order,
            Guid.CreateVersion7(),
            FiscalSamples.Payment,
            amount,
            "EUR",
            FiscalSamples.At,
            Lines: line is null ? null : [line]));

    private async Task SendAsync(ICommand<Result> command)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        (await scope.ServiceProvider
            .GetRequiredService<IDispatcher>()
            .SendAsync(command, TestContext.Current.CancellationToken)).IsSuccess.ShouldBeTrue();
    }
}
