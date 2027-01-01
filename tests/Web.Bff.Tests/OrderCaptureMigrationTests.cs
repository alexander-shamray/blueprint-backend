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

/// <summary>ADR-257's capture columns on <c>bff.Orders</c>, down over orders a capture reached and up again.</summary>
/// <remarks>On a database of its own beside the fixture's, so no suite sees ADR-257's schema half migrated.</remarks>
[Collection(nameof(BffIntegrationCollection))]
public sealed class OrderCaptureMigrationTests(BffServiceFixture fixture)
{
    private const string Before = "AddOrderPaymentAction";
    private const string Added = "AddOrderCapture";

    private static readonly DateTimeOffset At = new(2026, 11, 3, 10, 0, 0, TimeSpan.FromHours(1));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_way_down_runs_over_an_order_only_a_capture_reached_and_keeps_the_others()
    {
        await using BffDbContext db = await AtAsync(Added);
        Guid captured = Guid.CreateVersion7();
        Guid authorised = Guid.CreateVersion7();
        Guid refunded = Guid.CreateVersion7();
        Guid placed = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO bff.Orders (OrderId, CapturedAt, CapturedAmount, PaymentCurrency, FirstSeenAt, AsOf)
            VALUES ({captured}, {At}, 59.97, 'GBP', {At}, {At});
            INSERT INTO bff.Orders
                (OrderId, AuthorisedAt, AuthorisedAmount, CapturedAt, CapturedAmount, PaymentCurrency,
                 FirstSeenAt, AsOf)
            VALUES ({authorised}, {At}, 59.97, {At}, 59.97, 'GBP', {At}, {At});
            INSERT INTO bff.Orders
                (OrderId, RefundedAt, RefundedAmount, CapturedAt, CapturedAmount, PaymentCurrency, FirstSeenAt, AsOf)
            VALUES ({refunded}, {At}, 10.00, {At}, 59.97, 'GBP', {At}, {At});
            INSERT INTO bff.Orders (OrderId, FirstSeenAt, AsOf)
            VALUES ({placed}, {At}, {At});
            """,
            Ct);

        await db.GetService<IMigrator>().MigrateAsync(Before, Ct);

        (await CurrencyAsync(db, captured)).ShouldBeNull("the amount it was the currency of has gone with its column");
        (await CurrencyAsync(db, authorised)).ShouldBe("GBP");
        (await CurrencyAsync(db, refunded)).ShouldBe("GBP");
        (await CurrencyAsync(db, placed)).ShouldBeNull();
        (await db.Database
            .SqlQuery<int>(
                $"""
                SELECT Value = COUNT(*)
                FROM sys.columns
                WHERE object_id = OBJECT_ID('bff.Orders') AND name LIKE 'Captured%'
                """)
            .SingleAsync(Ct))
            .ShouldBe(0);

        // And up again over what the way down left, as a release made a second time would.
        await db.GetService<IMigrator>().MigrateAsync(Added, Ct);
        await db.Database.ExecuteSqlAsync(
            $"""
            UPDATE bff.Orders
            SET CapturedAt = {At}, CapturedAmount = 59.97, PaymentCurrency = 'GBP'
            WHERE OrderId = {captured}
            """,
            Ct);
        (await CurrencyAsync(db, captured)).ShouldBe("GBP");
    }

    private static Task<string?> CurrencyAsync(BffDbContext db, Guid order) =>
        db.Database
            .SqlQuery<string?>($"SELECT Value = PaymentCurrency FROM bff.Orders WHERE OrderId = {order}")
            .SingleAsync(Ct);

    /// <summary>A context on a fresh database, migrated as far as <paramref name="migration"/>.</summary>
    private async Task<BffDbContext> AtAsync(string migration)
    {
        DbConnectionStringBuilder connection = new() { ConnectionString = fixture.ConnectionString };
        connection["Database"] = "OrderCaptureMigration_" + Guid.NewGuid().ToString("N");

        BffDbContext db = new(
            new DbContextOptionsBuilder<BffDbContext>()
                .UseSqlServer(new SqlConnectionStringBuilder(connection.ConnectionString).ConnectionString)
                .Options);

        await db.GetService<IMigrator>().MigrateAsync(migration, Ct);
        return db;
    }
}
