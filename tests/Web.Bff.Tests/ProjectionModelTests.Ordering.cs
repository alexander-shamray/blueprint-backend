// Removed with: Ordering
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Shouldly;
using Web.Bff.Persistence;
using Xunit;

namespace Web.Bff.Tests;

public sealed partial class ProjectionModelTests
{
    [Fact]
    public void Any_order_event_can_create_an_order_row_so_only_the_key_the_instants_and_two_defaults_are_required()
    {
        using BffDbContext db = Context();
        IEntityType orders = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(OrderRow))!;

        string[] required = [.. orders.GetProperties().Where(p => !p.IsNullable).Select(p => p.Name)];

        required.ShouldBe(
            [
                nameof(OrderRow.OrderId),
                nameof(OrderRow.FirstSeenAt),
                nameof(OrderRow.AsOf),
                nameof(OrderRow.ErasedUnder),
                nameof(OrderRow.PricedAttempt)
            ],
            ignoreOrder: true);

        // The list is what the Ordering events write; a payment or shipment event creating the row leaves the default.
        // The attempt's is the placement's own, which every event but a re-pricing leaves.
        orders.FindProperty(nameof(OrderRow.ErasedUnder))!.GetDefaultValueSql().ShouldBe("N'[]'");
        orders.FindProperty(nameof(OrderRow.PricedAttempt))!.GetDefaultValue().ShouldBe(1);
    }

    [Fact]
    public void The_reads_index_seeks_owned_rows_newest_first()
    {
        using BffDbContext db = Context();
        IIndex owned = db
            .GetService<IDesignTimeModel>().Model
            .FindEntityType(typeof(OrderRow))!
            .GetIndexes()
            .Single(i => i.GetDatabaseName() == "IX_Orders_Owned");

        owned.Properties.Select(p => p.Name).ShouldBe(
            [nameof(OrderRow.CustomerId), nameof(OrderRow.FirstSeenAt), nameof(OrderRow.OrderId)]);
        owned.IsDescending.ShouldBe([false, true, true]);
        owned.GetFilter().ShouldBe("[CustomerId] IS NOT NULL");
    }

    [Fact]
    public void The_pairs_one_handler_writes_together_the_two_vocabularies_and_both_currencies_are_constrained()
    {
        using BffDbContext db = Context();
        IEntityType orders = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(OrderRow))!;

        orders.GetCheckConstraints().Select(c => c.ModelName).ShouldBe(
            [
                "CK_Orders_Authorisation",
                "CK_Orders_AuthorisationAmount",
                "CK_Orders_Breakdown",
                "CK_Orders_CancelOutcome",
                "CK_Orders_Cancellation",
                "CK_Orders_Capture",
                "CK_Orders_PaymentAction",
                "CK_Orders_PaymentActionKind",
                "CK_Orders_PaymentCurrency",
                "CK_Orders_Refund",
                "CK_Orders_Total"
            ],
            ignoreOrder: true);
    }

    [Fact]
    public void Both_currencies_are_bounded_to_an_iso_code()
    {
        using BffDbContext db = Context();
        IEntityType orders = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(OrderRow))!;

        orders.FindProperty(nameof(OrderRow.Currency))!.GetMaxLength().ShouldBe(ProjectionLimits.CurrencyLength);
        orders
            .FindProperty(nameof(OrderRow.PaymentCurrency))!
            .GetMaxLength()
            .ShouldBe(ProjectionLimits.CurrencyLength);
    }

    [Fact]
    public void A_line_is_keyed_by_its_position_and_goes_with_its_order()
    {
        using BffDbContext db = Context();
        IEntityType lines = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(OrderLineRow))!;

        lines.FindPrimaryKey()!.Properties.Select(p => p.Name).ShouldBe(
            [nameof(OrderLineRow.OrderId), nameof(OrderLineRow.LineNumber)]);

        IForeignKey order = lines.GetForeignKeys().Single();
        order.PrincipalEntityType.ClrType.ShouldBe(typeof(OrderRow));
        order.DeleteBehavior.ShouldBe(DeleteBehavior.Cascade);
    }

    static partial void AddOrderTables(List<string> tables) =>
        tables.AddRange(
        [
            "bff.ErasedOrders",
            "bff.OrderLines",
            "bff.OrderPriceProposals",
            "bff.OrderProposals",
            "bff.OrderRefunds",
            "bff.Orders",
            "bff.ProductNames",
            "bff.Products"
        ]);
}
