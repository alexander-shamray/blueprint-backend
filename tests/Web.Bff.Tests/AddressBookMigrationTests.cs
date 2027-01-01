using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Web.Bff.Persistence;
using Xunit;

namespace Web.Bff.Tests;

/// <summary><c>AddAddressBook</c> over rows the version before wrote, in both directions (§7.4, ADR-272).</summary>
[Collection(nameof(BffIntegrationCollection))]
public sealed class AddressBookMigrationTests(BffServiceFixture fixture)
{
    // The last before it that is not the order tables', which go with Ordering (ADR-456).
    private const string Before = "DropInboxHandledAtIndex";

    // What the version before sends, which names no address id.
    private const string EarlierInsert =
        """
        INSERT INTO bff.SavedAddresses (CustomerId, Line1, City, PostalCode, Country, SavedAt, ErasedUnder)
        VALUES ({0}, {1}, N'Testville', N'T1', N'KZ', SYSDATETIMEOFFSET(), N'[]')
        """;

    private const string BookInsert =
        """
        INSERT INTO bff.SavedAddresses (CustomerId, AddressId, Line1, City, PostalCode, Country, SavedAt)
        VALUES ({0}, {1}, {2}, N'Testville', N'T1', N'KZ', {3})
        """;

    [Fact]
    public async Task An_earlier_row_becomes_the_singular_entry_and_going_back_keeps_one_address_a_customer()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid migrated = Guid.CreateVersion7();
        Guid duringRollout = Guid.CreateVersion7();
        Guid withoutSingular = Guid.CreateVersion7();
        DateTimeOffset now = DateTimeOffset.UtcNow;

        SqlConnectionStringBuilder target = new(fixture.ConnectionString)
        {
            InitialCatalog = $"AddressBook{Guid.CreateVersion7():N}"
        };
        await using BffDbContext db = new(
            new DbContextOptionsBuilder<BffDbContext>().UseSqlServer(target.ConnectionString).Options);

        try
        {
            await db.Database.MigrateAsync(Before, ct);
            await db.Database.ExecuteSqlRawAsync(EarlierInsert, [migrated, "migrated"], ct);

            await db.Database.MigrateAsync(ct);
            await db.Database.ExecuteSqlRawAsync(EarlierInsert, [duringRollout, "during"], ct);

            (await db.SavedAddresses.AsNoTracking().Select(a => a.AddressId).ToListAsync(ct))
                .ShouldBe([Guid.Empty, Guid.Empty]);

            await db.Database.ExecuteSqlRawAsync(
                BookInsert,
                [migrated, Guid.CreateVersion7(), "later", now.AddDays(1)],
                ct);
            await db.Database.ExecuteSqlRawAsync(
                BookInsert,
                [withoutSingular, Guid.CreateVersion7(), "older", now.AddDays(-1)],
                ct);
            await db.Database.ExecuteSqlRawAsync(
                BookInsert,
                [withoutSingular, Guid.CreateVersion7(), "latest", now],
                ct);

            await db.Database.MigrateAsync(Before, ct);

            (await db.Database
                .SqlQueryRaw<string>("SELECT Value = Line1 FROM bff.SavedAddresses")
                .ToListAsync(ct)).ShouldBe(["migrated", "during", "latest"], ignoreOrder: true);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }
}
