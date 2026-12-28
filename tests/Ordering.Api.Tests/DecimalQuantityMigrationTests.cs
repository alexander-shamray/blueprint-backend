using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Ordering.Infrastructure.Persistence;
using Ordering.TestSupport;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>The decimal quantity's way down, on a database of its own beside the fixture's.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class DecimalQuantityMigrationTests(ServiceFixture fixture)
{
    private const string Before = "AddProductSuspensions";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_way_down_refuses_a_fraction_it_would_lose_and_runs_once_there_is_none()
    {
        await using OrderingDbContext db = Own();
        IMigrator migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("WidenQuantitiesToDecimal", Ct);
        Guid order = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO ordering.Orders
                (Id, CustomerId, Status, Currency, PlacedAt, ShipToLine1, ShipToCity, ShipToPostalCode, ShipToCountry)
            VALUES
                ({order}, NEWID(), N'Confirmed', N'EUR', SYSDATETIMEOFFSET(), N'1 Test Street', N'Almaty', N'1', N'KZ');
            INSERT INTO ordering.OrderLines (Id, OrderId, ProductId, Quantity, UnitPriceAmount, UnitPriceCurrency)
            VALUES (NEWID(), {order}, NEWID(), 1.5, 5, N'EUR');
            """,
            Ct);

        SqlException refused = await Should.ThrowAsync<SqlException>(() => migrator.MigrateAsync(Before, Ct));

        refused.Message.ShouldContain("fractional quantity");
        (await QuantityAsync(db)).ShouldBe(1.5m, "the refusal changed nothing");

        await db.Database.ExecuteSqlAsync($"UPDATE ordering.OrderLines SET Quantity = 2", Ct);
        await migrator.MigrateAsync(Before, Ct);

        (await QuantityAsync(db)).ShouldBe(2m);
    }

    private static Task<decimal> QuantityAsync(OrderingDbContext db) =>
        db.Database
            .SqlQuery<decimal>($"SELECT Value = CAST(Quantity AS decimal(19, 3)) FROM ordering.OrderLines")
            .SingleAsync(Ct);

    private OrderingDbContext Own() => new(
        new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(
                new SqlConnectionStringBuilder(fixture.ConnectionString)
                {
                    InitialCatalog = "DecimalQuantityMigration_" + Guid.NewGuid().ToString("N")
                }.ConnectionString)
            .Options);
}
