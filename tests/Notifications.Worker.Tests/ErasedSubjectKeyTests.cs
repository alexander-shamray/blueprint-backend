using System.Data;
using Common.Application;
using Common.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Notifications.Application.Privacy.ErasePersonalData;
using Notifications.Infrastructure.Persistence;
using Notifications.TestSupport;
using Shouldly;
using Xunit;

namespace Notifications.Worker.Tests;

/// <summary>ADR-390: what an erasure check reads does not grow with the requests other subjects closed.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ErasedSubjectKeyTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 9, 0, 0, TimeSpan.Zero);

    private readonly Guid _subject = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();
        await ClearAsync();
    }

    public async ValueTask DisposeAsync() => await ClearAsync();

    [Fact]
    public async Task A_check_over_every_request_reads_as_much_however_many_have_closed()
    {
        await OthersCloseAsync(10);
        (bool erased, long few) = await AskAsync(_subject, [], DateTimeOffset.MinValue);
        erased.ShouldBeFalse();

        await OthersCloseAsync(500);
        (erased, long many) = await AskAsync(_subject, [], DateTimeOffset.MinValue);
        erased.ShouldBeFalse();

        many.ShouldBe(few);
        few.ShouldBe(1, "the count over the key, and no audit row to hash");
    }

    [Fact]
    public async Task A_subject_whose_request_closed_long_ago_is_found_and_reads_as_little()
    {
        await EraseAsync(Guid.CreateVersion7(), _subject);
        await CloseAllAsync(Now.AddYears(-2));
        await OthersCloseAsync(500);

        (bool erased, long read) = await AskAsync(_subject, [], DateTimeOffset.MinValue);

        erased.ShouldBeTrue();
        read.ShouldBe(1);
    }

    [Fact]
    public async Task A_row_from_before_keys_is_still_found_by_its_hash()
    {
        await ErasedSubjectIntakeTests.RecordErasureAsync(
            fixture,
            _subject,
            Now.AddYears(-2),
            closedAt: Now.AddYears(-2));
        await OthersCloseAsync(20);

        (bool erased, long read) = await AskAsync(_subject, [], DateTimeOffset.MinValue);

        erased.ShouldBeTrue();
        read.ShouldBe(2, "the one row with no key, and the count over the key");
    }

    [Fact]
    public async Task A_reissue_gives_a_row_from_before_keys_its_subjects_key()
    {
        Guid request = await ErasedSubjectIntakeTests.RecordErasureAsync(fixture, _subject, Now.AddDays(-1));

        await EraseAsync(request, _subject);

        (bool erased, long read) = await AskAsync(_subject, [], DateTimeOffset.MinValue);
        erased.ShouldBeTrue();
        read.ShouldBe(1, "the row is no longer one a check has to try");
    }

    [Fact]
    public async Task A_second_request_for_a_subject_keeps_one_key()
    {
        await EraseAsync(Guid.CreateVersion7(), _subject);
        await EraseAsync(Guid.CreateVersion7(), _subject);

        (await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM notifications.ErasedSubjectKeys")).ShouldBe(1);
    }

    [Fact]
    public async Task A_keyed_subject_is_still_judged_by_the_requests_that_count()
    {
        Guid request = Guid.CreateVersion7();
        await EraseAsync(request, _subject);

        (await AskAsync(_subject, [], Now)).Erased.ShouldBeTrue("the request is open");
        (await AskAsync(_subject, [request], Now)).Erased.ShouldBeFalse("the order was placed under it (ADR-099)");
        (await AskAsync(_subject, [request], DateTimeOffset.MinValue)).Erased.ShouldBeFalse();

        await CloseAllAsync(Now - PersonalDataErasure.ClockMargin - TimeSpan.FromHours(1));

        (await AskAsync(_subject, [], Now)).Erased.ShouldBeFalse("closed before the data left its owner (ADR-139)");
        (await AskAsync(_subject, [], Now.AddDays(-1))).Erased.ShouldBeTrue();
    }

    private async Task EraseAsync(Guid request, Guid subject)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        Result<int> erased = await scope.ServiceProvider
            .GetRequiredService<IDispatcher>()
            .SendAsync(new ErasePersonalDataCommand(request, subject), Ct);

        erased.IsSuccess.ShouldBeTrue();
    }

    private Task CloseAllAsync(DateTimeOffset closedAt) =>
        fixture.ExecuteAsync("UPDATE notifications.PersonalDataErasures SET ClosedAt = {0}", closedAt);

    /// <summary>Closed requests of other subjects, as the erasure leaves them.</summary>
    private Task OthersCloseAsync(int count) =>
        fixture.ExecuteAsync(
            """
            INSERT INTO notifications.PersonalDataErasures
                (RequestId, SubjectHash, Count, ErasedAt, ClosedAt, SubjectKeyed)
            SELECT NEWID(), REPLICATE('0', 64), 0, {1}, {1}, 1
            FROM GENERATE_SERIES(1, {0});
            """,
            count,
            Now.AddDays(-30));

    private async Task<(bool Erased, long Read)> AskAsync(
        Guid subject,
        IReadOnlyCollection<Guid> placedAfter,
        DateTimeOffset sourcedAt)
    {
        using CountingConnections connections = new(fixture.ConnectionString);
        bool erased = await new SqlErasedSubjects(connections).IsErasedAsync(subject, placedAfter, sourcedAt, Ct);

        return (erased, connections.RowsRead);
    }

    private async Task ClearAsync()
    {
        await fixture.ExecuteAsync("DELETE FROM notifications.PersonalDataErasures;");
        await fixture.ExecuteAsync("DELETE FROM notifications.ErasedSubjectKeys;");
    }

    /// <summary>Counts the rows the server returned over the one connection a check opens.</summary>
    private sealed class CountingConnections(string connectionString) : IDbConnectionFactory, IDisposable
    {
        private SqlConnection? _last;

        public long RowsRead => (long)_last!.RetrieveStatistics()["SelectRows"]!;

        public IDbConnection Create()
        {
            _last.ShouldBeNull("a check asks over one connection");
            _last = new SqlConnection(connectionString) { StatisticsEnabled = true };

            return _last;
        }

        public void Dispose() => _last?.Dispose();
    }
}
