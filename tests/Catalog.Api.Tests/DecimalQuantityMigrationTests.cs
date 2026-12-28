using Catalog.Infrastructure.Persistence;
using Catalog.TestSupport;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Shouldly;
using Xunit;

namespace Catalog.Api.Tests;

/// <summary>The decimal quantity's way down, on a database of its own beside the fixture's.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class DecimalQuantityMigrationTests(ServiceFixture fixture)
{
    private const string Before = "AddProductGallery";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_way_down_refuses_a_fraction_it_would_lose_and_runs_once_there_is_none()
    {
        await using CatalogDbContext db = Own();
        IMigrator migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("WidenQuantitiesToDecimal", Ct);
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO catalog.StockLevels (ProductId, QuantityAvailable, AsOf)
            VALUES (NEWID(), 1.5, SYSDATETIMEOFFSET());
            """,
            Ct);

        SqlException refused = await Should.ThrowAsync<SqlException>(() => migrator.MigrateAsync(Before, Ct));

        refused.Message.ShouldContain("fractional quantity");
        (await QuantityAsync(db)).ShouldBe(1.5m, "the refusal changed nothing");

        await db.Database.ExecuteSqlAsync($"UPDATE catalog.StockLevels SET QuantityAvailable = 2", Ct);
        await migrator.MigrateAsync(Before, Ct);

        (await QuantityAsync(db)).ShouldBe(2m);
    }

    private static Task<decimal> QuantityAsync(CatalogDbContext db) =>
        db.Database
            .SqlQuery<decimal>($"SELECT Value = CAST(QuantityAvailable AS decimal(19, 3)) FROM catalog.StockLevels")
            .SingleAsync(Ct);

    private CatalogDbContext Own() => new(
        new DbContextOptionsBuilder<CatalogDbContext>()
            .UseSqlServer(
                new SqlConnectionStringBuilder(fixture.ConnectionString)
                {
                    InitialCatalog = "DecimalQuantityMigration_" + Guid.NewGuid().ToString("N")
                }.ConnectionString)
            .Options);
}
