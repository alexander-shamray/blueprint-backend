using Common.TestSupport;
using Inventory.Domain.Locations;
using Inventory.Infrastructure.Persistence;
using Inventory.Migrator;
using Inventory.TestSupport;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;
using Xunit;

namespace Inventory.Api.Tests;

/// <summary>ADR-317's first location, on a database of its own, since every reset truncates the collection's.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class LocationMigrationTests(ServiceFixture fixture)
{
    [Fact]
    public async Task The_migration_leaves_one_enabled_location_for_todays_stock()
    {
        string database = new SqlConnectionStringBuilder(fixture.ConnectionString)
        {
            InitialCatalog = $"InventoryLocations{Guid.CreateVersion7():N}"
        }.ConnectionString;

        string[] args =
        [
            $"--ConnectionStrings:InventoryMigrator={database}",
            .. MigratorRun.PlaintextTestContainers("Inventory"),
        ];

        using (IHost host = MigratorHost.Build(args))
        {
            using IServiceScope scope = host.Services.CreateScope();
            (await MigratorCommand.RunAsync(scope.ServiceProvider, TestContext.Current.CancellationToken)).ShouldBe(0);
        }

        await using InventoryDbContext db = new(
            new DbContextOptionsBuilder<InventoryDbContext>().UseSqlServer(database).Options);
        Location first = (await db.Locations.AsNoTracking().ToArrayAsync(TestContext.Current.CancellationToken))
            .ShouldHaveSingleItem();

        first.Id.ShouldBe(new LocationId(Guid.Parse("0199b0c4-0000-7000-8000-000000000001")));
        first.Code.ShouldBe("MAIN");
        first.Name.ShouldBe("Main");
        first.Rank.ShouldBe(0);
        first.Enabled.ShouldBeTrue();
    }
}
