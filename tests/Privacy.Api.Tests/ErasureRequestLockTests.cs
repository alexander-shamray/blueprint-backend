using System.Data.Common;
using System.Diagnostics;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Privacy.Application.ErasureRequests;
using Privacy.Infrastructure.Persistence;
using Privacy.TestSupport;
using Shouldly;
using Xunit;

namespace Privacy.Api.Tests;

/// <summary>The lock's timeout against a real engine: told from any other fault, and typed.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ErasureRequestLockTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);

    public ValueTask InitializeAsync() => new(fixture.ResetAsync());

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_lock_held_past_the_wait_is_a_typed_fault_and_not_the_engines()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid requestId = Guid.CreateVersion7();

        // The holder is a bare connection: the production retry strategy refuses a transaction started outside it.
        await using SqlConnection holder = new(fixture.ConnectionString);
        await holder.OpenAsync(ct);
        await using SqlTransaction held = await HoldAsync(holder, requestId, ct);

        await using AsyncServiceScope waiter = fixture.Factory.Services.CreateAsyncScope();
        PrivacyDbContext waiting = waiter.ServiceProvider.GetRequiredService<PrivacyDbContext>();

        long asked = Stopwatch.GetTimestamp();

        // Waits out the lock's ten seconds, which is the cost of proving the timeout rather than a stand-in for it.
        ErasureLockNotTakenException thrown = await Should.ThrowAsync<ErasureLockNotTakenException>(
            () => waiting.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var tx = await waiting.Database.BeginTransactionAsync(ct);
                await new ErasureRequestRepository(waiting).GetLockedAsync(requestId, ct);
            }));

        thrown.InnerException.ShouldBeOfType<SqlException>().Number
            .ShouldBe(ErasureRequestRepository.LockNotTakenNumber);
        thrown.InnerException.Message.ShouldContain("sp_getapplock returned -1.");
        Stopwatch.GetElapsedTime(asked).ShouldBeGreaterThanOrEqualTo(ErasureRequestRepository.LockWait);
    }

    [Fact]
    public async Task A_wait_the_engine_ends_early_is_asked_for_again()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid requestId = Guid.CreateVersion7();
        await using SqlConnection holder = new(fixture.ConnectionString);
        await holder.OpenAsync(ct);
        await using SqlTransaction held = await HoldAsync(holder, requestId, ct);

        ShortenFirstLockWait shorten = new();
        await using PrivacyDbContext waiting = new(
            new DbContextOptionsBuilder<PrivacyDbContext>()
                .UseSqlServer(fixture.ConnectionString)
                .AddInterceptors(shorten)
                .Options);
        await using var tx = await waiting.Database.BeginTransactionAsync(ct);

        Task waiter = new ErasureRequestRepository(waiting).GetLockedAsync(requestId, ct);
        await Task.WhenAny(shorten.AskedAgain.Task, waiter).WaitAsync(Deadline, ct);
        await held.RollbackAsync(ct);

        await waiter.WaitAsync(Deadline, ct);
        shorten.AskedAgain.Task.IsCompletedSuccessfully.ShouldBeTrue("the first wait ended while the lock was held");
    }

    private static async Task<SqlTransaction> HoldAsync(SqlConnection holder, Guid requestId, CancellationToken ct)
    {
        SqlTransaction held = holder.BeginTransaction();
        await using SqlCommand take = holder.CreateCommand();
        take.Transaction = held;
        take.CommandText =
            """
            EXEC sp_getapplock @Resource = @r, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 0
            """;
        take.Parameters.AddWithValue("@r", $"privacy.erasure.request.{requestId:N}");
        await take.ExecuteNonQueryAsync(ct);

        return held;
    }

    /// <summary>Has the engine end the first wait for the lock at once, as SQL Server can.</summary>
    private sealed class ShortenFirstLockWait : DbCommandInterceptor
    {
        private int _asks;

        public TaskCompletionSource AskedAgain { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("sp_getapplock", StringComparison.Ordinal))
            {
                if (++_asks == 1)
                    command.Parameters[1].Value = 1;
                else
                    AskedAgain.TrySetResult();
            }

            return ValueTask.FromResult(result);
        }
    }
}
