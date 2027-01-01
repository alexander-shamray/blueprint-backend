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

/// <summary>The decimal quantity's way down, on a database of its own beside the fixture's.</summary>
[Collection(nameof(BffIntegrationCollection))]
public sealed class DecimalQuantityMigrationTests(BffServiceFixture fixture)
{
    private static readonly DateTimeOffset At = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_way_down_refuses_a_fraction_it_would_lose_and_runs_once_there_is_none()
    {
        DbConnectionStringBuilder connection = new() { ConnectionString = fixture.ConnectionString };
        connection["Database"] = "DecimalQuantityMigration_" + Guid.NewGuid().ToString("N");
        await using BffDbContext db = new(
            new DbContextOptionsBuilder<BffDbContext>()
                .UseSqlServer(new SqlConnectionStringBuilder(connection.ConnectionString).ConnectionString)
                .Options);
        IMigrator migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("WidenQuantitiesToDecimal", Ct);
        Guid order = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO bff.Orders (OrderId, FirstSeenAt, AsOf)
            VALUES ({order}, {At}, {At});
            INSERT INTO bff.OrderLines (OrderId, LineNumber, ProductId, Quantity, UnitPrice)
            VALUES ({order}, 1, {Guid.CreateVersion7()}, 1.5, 2);
            """,
            Ct);

        SqlException refused = await Should.ThrowAsync<SqlException>(() => migrator.MigrateAsync("AddAddressBook", Ct));

        refused.Message.ShouldContain("fractional quantity");
        (await QuantityAsync(db)).ShouldBe(1.5m, "the refusal changed nothing");

        await db.Database.ExecuteSqlAsync($"UPDATE bff.OrderLines SET Quantity = 2", Ct);
        await migrator.MigrateAsync("AddAddressBook", Ct);

        (await QuantityAsync(db)).ShouldBe(2m);
    }

    private static Task<decimal> QuantityAsync(BffDbContext db) =>
        db.Database
            .SqlQuery<decimal>($"SELECT Value = CAST(Quantity AS decimal(18, 3)) FROM bff.OrderLines")
            .SingleAsync(Ct);
}
