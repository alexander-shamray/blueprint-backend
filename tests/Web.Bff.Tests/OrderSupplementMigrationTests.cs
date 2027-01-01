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

/// <summary>ADR-379's way down, on a database of its own beside the fixture's.</summary>
[Collection(nameof(BffIntegrationCollection))]
public sealed class OrderSupplementMigrationTests(BffServiceFixture fixture)
{
    private static readonly DateTimeOffset At = new(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_way_down_closes_a_proposal_the_buyer_accepted_and_leaves_an_open_one()
    {
        DbConnectionStringBuilder connection = new() { ConnectionString = fixture.ConnectionString };
        connection["Database"] = "OrderSupplementMigration_" + Guid.NewGuid().ToString("N");
        await using BffDbContext db = new(
            new DbContextOptionsBuilder<BffDbContext>()
                .UseSqlServer(new SqlConnectionStringBuilder(connection.ConnectionString).ConnectionString)
                .Options);
        IMigrator migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("AddProposalPayments", Ct);
        Guid order = Guid.CreateVersion7();
        Guid accepted = Guid.CreateVersion7();
        Guid open = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO bff.Orders (OrderId, FirstSeenAt, AsOf)
            VALUES ({order}, {At}, {At});
            INSERT INTO bff.OrderProposals
                (OrderId, ProposalId, Currency, TotalAmount, Lines, ProposedAt, ExpiresAt, SupplementAmount,
                SupplementSequence)
            VALUES
                ({order}, {accepted}, 'GBP', 25.25, '[]', {At}, {At}, 5.25, 1),
                ({order}, {open}, 'GBP', 25.25, '[]', {At}, {At}, NULL, NULL);
            """,
            Ct);

        await migrator.MigrateAsync("AddOrderReceiptIssuedAt", Ct);

        Guid[] pending = await db.Database
            .SqlQuery<Guid>($"SELECT Value = ProposalId FROM bff.OrderProposals WHERE ClosedAt IS NULL")
            .ToArrayAsync(Ct);
        pending.ShouldBe([open], "the version before shows whatever has no end, and it ends one as it is accepted");
    }
}
