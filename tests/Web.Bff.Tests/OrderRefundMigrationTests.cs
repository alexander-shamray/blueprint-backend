// Removed with: Ordering
using System.Data.Common;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Shouldly;
using Web.Bff.Persistence;
using Xunit;

namespace Web.Bff.Tests;

/// <summary>ADR-258's <c>bff.OrderRefunds</c> over orders the version before refunded, up and down.</summary>
/// <remarks>On a database of its own beside the fixture's, so no suite sees ADR-258's schema half migrated.</remarks>
[Collection(nameof(BffIntegrationCollection))]
public sealed class OrderRefundMigrationTests(BffServiceFixture fixture)
{
    private const string Before = "AddOrderCapture";
    private const string Added = "AddOrderRefunds";

    private static readonly DateTimeOffset At = new(2026, 11, 3, 10, 0, 0, TimeSpan.FromHours(1));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_order_refunded_before_keeps_its_refund_as_a_row_and_one_never_refunded_has_none()
    {
        await using BffDbContext db = await AtAsync(Before);
        Guid refunded = Guid.CreateVersion7();
        Guid untouched = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO bff.Orders (OrderId, RefundedAt, RefundedAmount, PaymentCurrency, FirstSeenAt, AsOf)
            VALUES ({refunded}, {At}, 59.97, 'GBP', {At}, {At});
            INSERT INTO bff.Orders (OrderId, FirstSeenAt, AsOf)
            VALUES ({untouched}, {At}, {At});
            """,
            Ct);

        await db.GetService<IMigrator>().MigrateAsync(Added, Ct);

        OrderRefundRow row = await db.OrderRefunds.SingleAsync(Ct);
        row.OrderId.ShouldBe(refunded);
        row.RefundId.ShouldBe(refunded, "the version before named no refund, and an order had one");
        row.Amount.ShouldBe(59.97m);
        row.RefundedAt.ShouldBe(At);
    }

    [Fact]
    public async Task The_way_down_runs_and_leaves_each_order_its_sum()
    {
        await using BffDbContext db = await AtAsync(Added);
        Guid order = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO bff.Orders (OrderId, RefundedAt, RefundedAmount, PaymentCurrency, FirstSeenAt, AsOf)
            VALUES ({order}, {At}, 15.25, 'GBP', {At}, {At});
            INSERT INTO bff.OrderRefunds (OrderId, RefundId, Amount, RefundedAt)
            VALUES ({order}, NEWID(), 10.00, {At}), ({order}, NEWID(), 5.25, {At});
            """,
            Ct);

        await db.GetService<IMigrator>().MigrateAsync(Before, Ct);

        (await db.Database
            .SqlQuery<int>($"SELECT Value = COUNT(*) FROM sys.tables WHERE name = 'OrderRefunds'")
            .SingleAsync(Ct))
            .ShouldBe(0);
        (await db.Database
            .SqlQuery<decimal>($"SELECT Value = RefundedAmount FROM bff.Orders WHERE OrderId = {order}")
            .SingleAsync(Ct))
            .ShouldBe(15.25m);

        // And up again over what the way down left: the sum is the one refund the table can then tell of.
        await db.GetService<IMigrator>().MigrateAsync(Added, Ct);
        (await db.OrderRefunds.SingleAsync(Ct)).Amount.ShouldBe(15.25m);
    }

    /// <summary>A context on a fresh database, migrated as far as <paramref name="migration"/>.</summary>
    private async Task<BffDbContext> AtAsync(string migration)
    {
        DbConnectionStringBuilder connection = new() { ConnectionString = fixture.ConnectionString };
        connection["Database"] = "OrderRefundMigration_" + Guid.NewGuid().ToString("N");

        BffDbContext db = new(
            new DbContextOptionsBuilder<BffDbContext>()
                .UseSqlServer(new SqlConnectionStringBuilder(connection.ConnectionString).ConnectionString)
                .Options);

        await db.GetService<IMigrator>().MigrateAsync(migration, Ct);
        return db;
    }
}
