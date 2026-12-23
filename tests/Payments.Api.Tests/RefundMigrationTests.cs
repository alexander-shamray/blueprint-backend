using System.Data.Common;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;
using Payments.Infrastructure.Persistence;
using Payments.TestSupport;
using Shouldly;
using Xunit;

namespace Payments.Api.Tests;

/// <summary>ADR-258's reshaping of <c>payments.Refunds</c> over rows of the shape before, up and down.</summary>
/// <remarks>On a database of its own beside the fixture's, so no suite sees ADR-258's schema half migrated.</remarks>
[Collection(nameof(IntegrationCollection))]
public sealed class RefundMigrationTests(ServiceFixture fixture)
{
    private const string Before = "AddIntentCapture";
    private const string Reshaped = "ReshapeRefunds";

    private static readonly DateTimeOffset VoidedAt = new(2026, 11, 3, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ReturnedAt = new(2026, 11, 4, 11, 0, 0, TimeSpan.FromHours(2));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Rows_of_the_shape_before_are_read_after_the_migration_each_under_its_kind_and_id()
    {
        await using PaymentsDbContext db = await AtAsync(Before);
        (Guid voided, Guid returned) = await PlantOldRowsAsync(db);

        await ToLatestAsync(db);

        RefundRepository refunds = new(db);

        Refund theVoid = (await refunds.ListAsync(FirstOf(voided), Ct)).ShouldHaveSingleItem();
        theVoid.Id.ShouldBe(new RefundId(voided), "a void keeps the key its row had");
        theVoid.Kind.ShouldBe(RefundKind.Void);
        theVoid.Status.ShouldBe(RefundStatus.Succeeded);
        theVoid.Reference.ShouldBe("psp_old_void");
        theVoid.Amount.ShouldBe(42.10m);
        theVoid.Currency.ShouldBe("EUR");
        theVoid.Reason.ShouldBe("order_cancelled");
        theVoid.RequestedAt.ShouldBe(VoidedAt);
        theVoid.SettledAt.ShouldBe(VoidedAt);
        theVoid.FailureReason.ShouldBeNull();

        Refund theRefund = (await refunds.ListAsync(FirstOf(returned), Ct)).ShouldHaveSingleItem();
        theRefund.Id.ShouldBe(
            new RefundId(RefundRequest.CancellationRefundId(returned)),
            "the SQL's mask is the C#'s, so a redelivered cancellation finds the row and a check its refund");
        theRefund.Kind.ShouldBe(RefundKind.Refund);
        theRefund.Status.ShouldBe(RefundStatus.Succeeded);
        theRefund.Reference.ShouldBe("psp_old_return");
        theRefund.Amount.ShouldBe(40m);
        theRefund.RequestedAt.ShouldBe(ReturnedAt);
        theRefund.SettledAt.ShouldBe(ReturnedAt);

        (await refunds.GetAsync(theRefund.Id, Ct)).ShouldBeSameAs(theRefund);
    }

    [Fact]
    public async Task A_row_whose_intent_is_gone_is_kept_as_a_void()
    {
        await using PaymentsDbContext db = await AtAsync(Before);
        Guid orphan = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO payments.Refunds (OrderId, Reference, Amount, Currency, VoidedAt)
            VALUES ({orphan}, 'psp_orphan', 1.00, 'EUR', {VoidedAt});
            """,
            Ct);

        await ToLatestAsync(db);

        Refund row = (await new RefundRepository(db).ListAsync(FirstOf(orphan), Ct)).ShouldHaveSingleItem();
        row.Kind.ShouldBe(RefundKind.Void, "no row is lost for want of its intent");
        row.Id.ShouldBe(new RefundId(orphan));
    }

    [Fact]
    public async Task The_way_down_runs_and_leaves_one_succeeded_row_an_order()
    {
        await using PaymentsDbContext db = await AtAsync(Before);
        (Guid voided, Guid returned) = await PlantOldRowsAsync(db);
        await db.GetService<IMigrator>().MigrateAsync(Reshaped, Ct);

        // What the key before cannot hold: a second refund of one order, a failed one, and one not settled.
        Guid many = Guid.CreateVersion7();
        Guid first = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO payments.Refunds
                (RefundId, OrderId, Kind, Status, Reason, Reference, Amount, Currency, VoidedAt, SettledAt)
            VALUES
                ({first}, {many}, 'Refund', 'Succeeded', N'goodwill', 'psp_many', 5, 'EUR', {VoidedAt}, {VoidedAt}),
                (NEWID(), {many}, 'Refund', 'Succeeded', N'goodwill', 'psp_many', 6, 'EUR', {ReturnedAt}, {ReturnedAt}),
                (NEWID(), {many}, 'Refund', 'Failed', N'goodwill', 'psp_many', 7, 'EUR', {VoidedAt}, {VoidedAt}),
                (NEWID(), {returned}, 'Refund', 'Accepted', N'goodwill', 'psp_old_return', 1, 'EUR', {VoidedAt}, NULL);
            """,
            Ct);

        await db.GetService<IMigrator>().MigrateAsync(Before, Ct);

        (await CountAsync(db, voided)).ShouldBe(1);
        (await CountAsync(db, returned)).ShouldBe(1);
        (await CountAsync(db, many)).ShouldBe(1);
        (await db.Database
            .SqlQuery<decimal>($"SELECT Value = Amount FROM payments.Refunds WHERE OrderId = {many}")
            .SingleAsync(Ct))
            .ShouldBe(5m, "the first that succeeded is the one the key before keeps");
        (await db.Database
            .SqlQuery<int>($"SELECT Value = COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('payments.Refunds')")
            .SingleAsync(Ct))
            .ShouldBe(5, "the five columns AddRefunds made");

        // And up again over what the way down left, as a release made a second time would.
        await ToLatestAsync(db);
        (await new RefundRepository(db).ListAsync(FirstOf(voided), Ct)).ShouldHaveSingleItem();
    }

    private static PaymentIntentId FirstOf(Guid order) => PaymentIntentId.First(new OrderId(order));

    // Past the reshaping, since the repository reads what every migration after it made.
    private static Task ToLatestAsync(PaymentsDbContext db) => db.GetService<IMigrator>().MigrateAsync(null, Ct);

    private static Task<int> CountAsync(PaymentsDbContext db, Guid order) =>
        db.Database
            .SqlQuery<int>($"SELECT Value = COUNT(*) FROM payments.Refunds WHERE OrderId = {order}")
            .SingleAsync(Ct);

    /// <summary>A void of an authorised intent and a return of a captured one, as the version before wrote.</summary>
    private static async Task<(Guid Voided, Guid Returned)> PlantOldRowsAsync(PaymentsDbContext db)
    {
        Guid voided = Guid.CreateVersion7();
        Guid returned = Guid.CreateVersion7();

        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO payments.PaymentIntents (OrderId, Status, Amount, Currency, Channel, Reference, CreatedAt)
            VALUES ({voided}, 'Authorised', 42.10, 'EUR', 'default', 'psp_old_void', {VoidedAt});
            INSERT INTO payments.PaymentIntents
                (OrderId, Status, Amount, Currency, Channel, Reference, CreatedAt, CapturedAmount, CapturedAt)
            VALUES ({returned}, 'Captured', 42.10, 'EUR', 'default', 'psp_old_return', {VoidedAt}, 40, {VoidedAt});
            INSERT INTO payments.Refunds (OrderId, Reference, Amount, Currency, VoidedAt)
            VALUES
                ({voided}, 'psp_old_void', 42.10, 'EUR', {VoidedAt}),
                ({returned}, 'psp_old_return', 40, 'EUR', {ReturnedAt});
            """,
            Ct);

        return (voided, returned);
    }

    /// <summary>A context on a fresh database, migrated as far as <paramref name="migration"/>.</summary>
    private async Task<PaymentsDbContext> AtAsync(string migration)
    {
        DbConnectionStringBuilder connection = new() { ConnectionString = fixture.ConnectionString };
        connection["Database"] = "RefundMigration_" + Guid.NewGuid().ToString("N");

        PaymentsDbContext db = new(
            new DbContextOptionsBuilder<PaymentsDbContext>()
                .UseSqlServer(new SqlConnectionStringBuilder(connection.ConnectionString).ConnectionString)
                .Options);

        await db.GetService<IMigrator>().MigrateAsync(migration, Ct);
        return db;
    }
}
