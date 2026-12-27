using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Infrastructure.Messaging;
using Ordering.Infrastructure.Persistence;
using Ordering.TestSupport;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>MassTransit's inbox, removed a bucket at a time by this service, not the library (ADR-182).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class SagaInboxCleanupTests(ServiceFixture fixture) : IAsyncLifetime
{
    // Far from the window on either side, so each test is about the predicate, not a boundary.
    private static DateTime LongAgo => DateTime.UtcNow.AddDays(-1);
    private static DateTime Recently => DateTime.UtcNow.AddMinutes(-1);

    // The rows' own consumer, so a read counts them alone: a saga transaction from an earlier test may still
    // commit a row of its own after the reset (ServiceFixture.ResetAsync).
    private static readonly Guid Consumer = Guid.CreateVersion7();

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // The library's index on Delivered alone put every delivery on its last page (ADR-182).
    [Fact]
    public async Task The_cleanup_index_leads_on_the_bucket_and_holds_only_delivered_rows()
    {
        (await fixture.ScalarAsync<string>(
            """
            SELECT Value = STRING_AGG(
                CONCAT(k.name, ':', k.columns, ':', k.filter_definition) COLLATE DATABASE_DEFAULT, ' | ')
                WITHIN GROUP (ORDER BY k.name)
            FROM (
                SELECT
                    i.name,
                    i.filter_definition,
                    columns = STRING_AGG(c.name, ',') WITHIN GROUP (ORDER BY ic.key_ordinal)
                FROM sys.indexes i
                INNER JOIN sys.index_columns ic
                    ON ic.object_id = i.object_id
                    AND ic.index_id = i.index_id
                    AND ic.key_ordinal > 0
                INNER JOIN sys.columns c
                    ON c.object_id = ic.object_id
                    AND c.column_id = ic.column_id
                WHERE i.object_id = OBJECT_ID('ordering.InboxState')
                    AND i.type = 2
                    AND i.is_primary_key = 0
                GROUP BY i.name, i.filter_definition) k
            """)).ShouldBe("IX_InboxState_CleanupBucket_Delivered:CleanupBucket,Delivered:([Delivered] IS NOT NULL)");

        (await fixture.ScalarAsync<string>(
            """
            SELECT Value = CONCAT(is_persisted, ':', definition)
            FROM sys.computed_columns
            WHERE object_id = OBJECT_ID('ordering.InboxState')
                AND name = 'CleanupBucket'
            """)).ShouldBe("0:(CONVERT([tinyint],[Id]&(15)))");
    }

    [Fact]
    public async Task A_delivered_row_past_the_window_is_removed_from_every_bucket()
    {
        // Two ids a bucket, so a pass that read one bucket, or one row a bucket, leaves rows behind.
        long[] ids = [.. Enumerable.Range(0, 2 * OrderingDbContext.InboxStateCleanupBuckets).Select(i => (long)i)];
        foreach (long id in ids)
            await InsertAsync(id, delivered: LongAgo);

        (await Cleanup().CleanUpAsync(TestContext.Current.CancellationToken)).ShouldBe(ids.Length);

        (await CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task A_row_inside_the_window_or_never_delivered_survives()
    {
        // Undelivered: its outbox rows may not have reached the broker, so removing it loses them (§9.5).
        await InsertAsync(1, delivered: null, received: LongAgo);
        await InsertAsync(2, delivered: Recently);
        await InsertAsync(3, delivered: LongAgo);

        (await Cleanup().CleanUpAsync(TestContext.Current.CancellationToken)).ShouldBe(1);

        (await fixture.ScalarAsync<string>(
            """
            SELECT Value = STRING_AGG(CONVERT(varchar(20), Id), ',') WITHIN GROUP (ORDER BY Id)
            FROM ordering.InboxState
            WHERE ConsumerId = {0}
            """,
            Consumer))
            .ShouldBe("1,2");
    }

    // Three replicas each ran every bucket and queued behind each other's deletes (ADR-189).
    [Fact]
    public async Task A_pass_while_another_replica_holds_the_pass_lock_removes_nothing()
    {
        await InsertAsync(1, delivered: LongAgo);
        await InsertAsync(2, delivered: LongAgo);

        await using SqlConnection replica = new(fixture.ConnectionString);
        await replica.OpenAsync(TestContext.Current.CancellationToken);
        (await TakePassLockAsync(replica)).ShouldBeTrue();

        (await Cleanup().CleanUpAsync(TestContext.Current.CancellationToken)).ShouldBe(0);
        (await CountAsync()).ShouldBe(2);

        await ReleasePassLockAsync(replica);

        (await Cleanup().CleanUpAsync(TestContext.Current.CancellationToken)).ShouldBe(2);

        // Released by the pass itself: a pooled session keeps a session lock until it is next reused.
        (await TakePassLockAsync(replica)).ShouldBeTrue();

        // And by this test, for the same reason, so a later test's pass is not refused.
        await ReleasePassLockAsync(replica);
    }

    // The delete's checks waited on consumers' rows in flight, holding the cleanup index meanwhile (ADR-189).
    [Fact]
    public async Task A_bucket_whose_row_a_transaction_holds_is_given_up_and_the_others_are_removed()
    {
        // One id a bucket, as CleanupBucket is the id's low four bits.
        long[] ids = [.. Enumerable.Range(0, OrderingDbContext.InboxStateCleanupBuckets).Select(i => (long)i)];
        foreach (long id in ids)
            await InsertAsync(id, delivered: LongAgo);

        await using SqlConnection consumer = new(fixture.ConnectionString);
        await consumer.OpenAsync(TestContext.Current.CancellationToken);
        await using SqlTransaction transaction = consumer.BeginTransaction();
        await using (SqlCommand hold = new(
            "UPDATE ordering.InboxState SET ReceiveCount = ReceiveCount + 1 WHERE Id = 5;",
            consumer,
            transaction))
            await hold.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);

        // A delete that waited on the open transaction would wait until this token, not pass.
        using CancellationTokenSource bound =
            CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        bound.CancelAfter(TimeSpan.FromSeconds(30));

        (await Cleanup().CleanUpAsync(bound.Token)).ShouldBe(ids.Length - 1);

        (await fixture.ScalarAsync<string>(
            """
            SELECT Value = STRING_AGG(CONVERT(varchar(20), Id), ',')
            FROM ordering.InboxState
            WHERE ConsumerId = {0}
            """,
            Consumer))
            .ShouldBe("5");

        await transaction.RollbackAsync(TestContext.Current.CancellationToken);

        (await Cleanup().CleanUpAsync(TestContext.Current.CancellationToken)).ShouldBe(1);
    }

    [Fact]
    public async Task The_cleanup_delete_seeks_its_bucket_s_expired_rows_rather_than_scanning()
    {
        // Compiled and never run, on a connection of its own, so the instance's plan cache is not read or touched.
        await using SqlConnection connection = new(fixture.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        await using (SqlCommand showPlan = new("SET SHOWPLAN_XML ON;", connection))
            await showPlan.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);

        // The service's statement, its parameters declared, since SHOWPLAN does not compile inside sp_executesql.
        await using SqlCommand delete = new(
            $"""
            DECLARE @Bucket tinyint = 3, @Before datetime2 = SYSUTCDATETIME();
            {SagaInboxCleanupService.CleanupSql}
            """,
            connection);

        List<string> plans = [];
        await using (SqlDataReader reader = await delete.ExecuteReaderAsync(TestContext.Current.CancellationToken))
        {
            do
            {
                while (await reader.ReadAsync(TestContext.Current.CancellationToken))
                    plans.Add(reader.GetString(0));
            }
            while (await reader.NextResultAsync(TestContext.Current.CancellationToken));
        }

        string plan = plans.Where(p => p.Contains("InboxState", StringComparison.Ordinal)).ShouldHaveSingleItem();

        // A scan would walk past rows in flight, whose locks a delivery holds until it commits.
        plan.ShouldContain("Index=\"[IX_InboxState_CleanupBucket_Delivered]\"");
        plan.ShouldContain("PhysicalOp=\"Index Seek\"");
        plan.ShouldNotContain("Scan\"");
    }

    private SagaInboxCleanupService Cleanup() =>
        fixture.Factory.Services.GetRequiredService<SagaInboxCleanupService>();

    private static async Task<bool> TakePassLockAsync(SqlConnection connection)
    {
        await using SqlCommand take = new(
            $"""
            DECLARE @taken int;
            EXEC @taken = sp_getapplock
                @Resource = '{SagaInboxCleanupService.PassLock}', @LockMode = 'Exclusive', @LockOwner = 'Session',
                @LockTimeout = 0;
            SELECT CONVERT(bit, CASE WHEN @taken >= 0 THEN 1 ELSE 0 END);
            """,
            connection);

        return (bool)(await take.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    private static async Task ReleasePassLockAsync(SqlConnection connection)
    {
        await using SqlCommand release = new(
            $"EXEC sp_releaseapplock @Resource = '{SagaInboxCleanupService.PassLock}', @LockOwner = 'Session';",
            connection);

        await release.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private Task InsertAsync(long id, DateTime? delivered, DateTime? received = null) =>
        fixture.ExecuteAsync(
            """
            INSERT INTO ordering.InboxState (Id, MessageId, ConsumerId, LockId, Received, ReceiveCount, Delivered)
            VALUES ({0}, NEWID(), {3}, NEWID(), {1}, 1, {2});
            """,
            id,
            received ?? delivered!.Value,
            new SqlParameter { SqlDbType = SqlDbType.DateTime2, Value = (object?)delivered ?? DBNull.Value },
            Consumer);

    private Task<int> CountAsync() =>
        fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM ordering.InboxState WHERE ConsumerId = {0}", Consumer);
}
