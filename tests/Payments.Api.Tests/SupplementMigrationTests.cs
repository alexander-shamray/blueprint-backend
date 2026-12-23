using System.Data.Common;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.Infrastructure.Persistence;
using Payments.TestSupport;
using Shouldly;
using Xunit;

namespace Payments.Api.Tests;

/// <summary>ADR-372's rekeying of <c>payments.PaymentIntents</c> over rows of the shape before, up and down.</summary>
/// <remarks>On a database of its own beside the fixture's, so no suite sees §7.4's schema half migrated.</remarks>
[Collection(nameof(IntegrationCollection))]
public sealed class SupplementMigrationTests(ServiceFixture fixture)
{
    private const string Before = "AddPaymentIntentTraceContext";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_row_of_the_shape_before_is_its_orders_first_payment_and_the_version_before_still_writes_one()
    {
        await using PaymentsDbContext db = await AtAsync(Before);
        Guid held = Guid.CreateVersion7();
        await InsertAsUnkeyedAsync(db, held);

        await db.GetService<IMigrator>().MigrateAsync(null, Ct);

        // A pod of the release before inserts no sequence while the roll-out lasts (§7.4).
        Guid later = Guid.CreateVersion7();
        await InsertAsUnkeyedAsync(db, later);

        PaymentIntentRepository intents = new(db);
        foreach (Guid order in (Guid[])[held, later])
        {
            PaymentIntent intent = (await intents.ListAsync(new OrderId(order), Ct)).ShouldHaveSingleItem();
            intent.Id.ShouldBe(PaymentIntentId.First(new OrderId(order)));
            intent.Amount.ShouldBe(42.10m);
        }
    }

    [Fact]
    public async Task The_way_down_keeps_each_orders_first_payment_and_goes_up_again()
    {
        await using PaymentsDbContext db = await AtAsync(null);
        Guid order = Guid.CreateVersion7();
        Guid first = Guid.CreateVersion7();
        Guid second = Guid.CreateVersion7();
        await InsertAsUnkeyedAsync(db, order);
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO payments.PaymentIntents
                (OrderId, Sequence, Status, Amount, Currency, Channel, Reference, CreatedAt)
            VALUES ({order}, 1, 'Captured', 5.20, 'EUR', 'default', 'psp_2', SYSDATETIMEOFFSET());
            INSERT INTO payments.PaymentSupplements (OrderId, Sequence, Amount, Currency)
            VALUES ({order}, 1, 5.20, 'EUR');
            INSERT INTO payments.Refunds
                (RefundId, OrderId, Sequence, Kind, Status, Reason, Reference, Amount, Currency, VoidedAt)
            VALUES
                ({first}, {order}, 0, 'Refund', 'Accepted', N'goodwill', 'psp_1', 1, 'EUR', SYSDATETIMEOFFSET()),
                ({second}, {order}, 1, 'Refund', 'Accepted', N'goodwill', 'psp_2', 1, 'EUR', SYSDATETIMEOFFSET());
            INSERT INTO payments.RefundLines (RefundId, LineId, Quantity, Amount)
            VALUES ({first}, NEWID(), 1, 1), ({second}, NEWID(), 1, 1);
            """,
            Ct);

        await db.GetService<IMigrator>().MigrateAsync(Before, Ct);

        (await ReferenceAsync(db, order)).ShouldBe("psp_1");
        (await db.Database
            .SqlQuery<Guid>(
                $"""
                SELECT Value = RefundId FROM payments.Refunds
                UNION ALL
                SELECT RefundId FROM payments.RefundLines
                """)
            .ToListAsync(Ct))
            .ShouldBe([first, first], "the supplement's refund goes with it, its lines first");

        await db.GetService<IMigrator>().MigrateAsync(null, Ct);
        (await new PaymentIntentRepository(db).ListAsync(new OrderId(order), Ct))
            .ShouldHaveSingleItem()
            .Sequence.ShouldBe(0);
    }

    // Names no sequence, as the version before does.
    private static Task<int> InsertAsUnkeyedAsync(PaymentsDbContext db, Guid order) =>
        db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO payments.PaymentIntents (OrderId, Status, Amount, Currency, Channel, Reference, CreatedAt)
            VALUES ({order}, 'Captured', 42.10, 'EUR', 'default', 'psp_1', SYSDATETIMEOFFSET());
            """,
            Ct);

    private static Task<string> ReferenceAsync(PaymentsDbContext db, Guid order) =>
        db.Database
            .SqlQuery<string>($"SELECT Value = Reference FROM payments.PaymentIntents WHERE OrderId = {order}")
            .SingleAsync(Ct);

    /// <summary>A context on a fresh database, migrated as far as <paramref name="migration"/>.</summary>
    private async Task<PaymentsDbContext> AtAsync(string? migration)
    {
        DbConnectionStringBuilder connection = new() { ConnectionString = fixture.ConnectionString };
        connection["Database"] = "SupplementMigration_" + Guid.NewGuid().ToString("N");

        PaymentsDbContext db = new(
            new DbContextOptionsBuilder<PaymentsDbContext>()
                .UseSqlServer(new SqlConnectionStringBuilder(connection.ConnectionString).ConnectionString)
                .Options);

        await db.GetService<IMigrator>().MigrateAsync(migration, Ct);
        return db;
    }
}
