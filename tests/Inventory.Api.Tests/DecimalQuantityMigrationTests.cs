using Inventory.Infrastructure.Persistence;
using Inventory.TestSupport;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Shouldly;
using Xunit;

namespace Inventory.Api.Tests;

/// <summary>The decimal quantity's way down, on a database of its own beside the fixture's.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class DecimalQuantityMigrationTests(ServiceFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Before = "IncludeProcessedAtInClaimIndex";

    [Theory]
    [InlineData(1.5, 0, 1)]
    [InlineData(2, 0.5, 1)]
    [InlineData(2, 1, 0.5)]
    public async Task The_way_down_refuses_a_fraction_in_any_of_the_three_columns(
        decimal available,
        decimal reserved,
        decimal line)
    {
        await using InventoryDbContext db = Own();
        IMigrator migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("WidenQuantitiesToDecimal", Ct);
        Guid order = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO inventory.StockItems (ProductId, Available, Reserved, UpdatedAt)
            VALUES (NEWID(), {available}, {reserved}, SYSDATETIMEOFFSET());
            INSERT INTO inventory.Reservations (OrderId, Status, UnavailableProductIds, CreatedAt, UpdatedAt)
            VALUES ({order}, N'Reserved', N'[]', SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET());
            INSERT INTO inventory.ReservationLines (OrderId, ProductId, Quantity)
            VALUES ({order}, NEWID(), {line});
            """,
            Ct);

        SqlException refused = await Should.ThrowAsync<SqlException>(() => migrator.MigrateAsync(Before, Ct));

        refused.Message.ShouldContain("fractional quantity");
        (await QuantitiesAsync(db)).ShouldBe(available + reserved + line, "the refusal changed nothing");

        await db.Database.ExecuteSqlAsync(
            $"""
            UPDATE inventory.StockItems SET Available = 2, Reserved = 1;
            UPDATE inventory.ReservationLines SET Quantity = 1;
            """,
            Ct);
        await migrator.MigrateAsync(Before, Ct);

        (await QuantitiesAsync(db)).ShouldBe(4m);
    }

    private static Task<decimal> QuantitiesAsync(InventoryDbContext db) =>
        db.Database
            .SqlQuery<decimal>(
                $"""
                SELECT Value = CAST(i.Available + i.Reserved + l.Quantity AS decimal(19, 3))
                FROM inventory.StockItems AS i
                CROSS JOIN inventory.ReservationLines AS l
                """)
            .SingleAsync(Ct);

    private InventoryDbContext Own() => new(
        new DbContextOptionsBuilder<InventoryDbContext>()
            .UseSqlServer(
                new SqlConnectionStringBuilder(fixture.ConnectionString)
                {
                    InitialCatalog = "DecimalQuantityMigration_" + Guid.NewGuid().ToString("N")
                }.ConnectionString)
            .Options);
}
