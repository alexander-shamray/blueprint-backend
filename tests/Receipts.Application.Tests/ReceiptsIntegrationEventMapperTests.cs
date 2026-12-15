using Common.Application;
using Common.Contracts;
using Common.Contracts.Receipts.V1;
using Common.Domain;
using Microsoft.Extensions.DependencyInjection;
using Receipts.Domain.Documents;
using Receipts.Domain.Documents.Events;
using Receipts.Domain.Orders;
using Shouldly;
using Xunit;

namespace Receipts.Application.Tests;

/// <summary>What Receipts tells the platform of a receipt that has ended (ADR-357).</summary>
public class ReceiptsIntegrationEventMapperTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);

    private readonly OrderId _order = OrderId.New();

    private readonly ReceiptId _receipt = ReceiptId.New();

    [Theory]
    [InlineData(ReceiptKind.Sale, ReceiptKinds.Sale)]
    [InlineData(ReceiptKind.Refund, ReceiptKinds.Refund)]
    public void An_issued_receipt_is_announced_under_its_order(ReceiptKind kind, string wire)
    {
        ReceiptIssued issued =
            Mapped<ReceiptIssued>(new ReceiptIssuedDomainEvent(_order, _receipt, kind, At));

        issued.OrderId.ShouldBe(_order.Value);
        issued.CorrelationId.ShouldBe(_order.Value);
        issued.ReceiptId.ShouldBe(_receipt.Value);
        issued.Kind.ShouldBe(wire);
        issued.OccurredAt.ShouldBe(At);
    }

    [Theory]
    [InlineData(ReceiptState.Refused, ReceiptOutcomes.Refused)]
    [InlineData(ReceiptState.Abandoned, ReceiptOutcomes.Abandoned)]
    public void A_failed_receipt_is_announced_with_how_it_failed(ReceiptState state, string wire)
    {
        ReceiptFailed failed =
            Mapped<ReceiptFailed>(new ReceiptFailedDomainEvent(_order, _receipt, ReceiptKind.Sale, state, At));

        failed.OrderId.ShouldBe(_order.Value);
        failed.CorrelationId.ShouldBe(_order.Value);
        failed.ReceiptId.ShouldBe(_receipt.Value);
        failed.Kind.ShouldBe(ReceiptKinds.Sale);
        failed.Outcome.ShouldBe(wire);
        failed.OccurredAt.ShouldBe(At);
    }

    // Broker data outlives the table, and is read by more people than it is (ADR-357).
    [Fact]
    public void No_event_names_what_the_fiscal_channel_called_a_receipt()
    {
        typeof(ReceiptIssued).Assembly.GetTypes()
            .Where(t => t.Namespace == typeof(ReceiptIssued).Namespace && t.IsAssignableTo(typeof(IIntegrationEvent)))
            .SelectMany(t => t.GetProperties().Select(p => p.Name))
            .Distinct()
            .ShouldBe(
                ["MessageId", "CorrelationId", "OccurredAt", "OrderId", "ReceiptId", "Kind", "Outcome"],
                ignoreOrder: true);
    }

    private static T Mapped<T>(IDomainEvent raised)
    {
        ServiceCollection services = new();
        services.AddReceiptsApplication();
        using ServiceProvider provider = services.BuildServiceProvider();
        using IServiceScope scope = provider.CreateScope();

        return scope.ServiceProvider
            .GetRequiredService<IIntegrationEventMapper>()
            .Map([raised])
            .ShouldHaveSingleItem()
            .ShouldBeOfType<T>();
    }
}
