using Common.Application;
using Common.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Application.Privacy.ErasePersonalData;
using Ordering.Infrastructure.Persistence;
using Ordering.TestSupport;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>ADR-390: what a placement reads of the erasures does not grow with the requests other subjects
/// raised.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ErasedSubjectKeyTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 9, 0, 0, TimeSpan.Zero);

    private readonly Guid _subject = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();
        await ClearAsync();
    }

    public async ValueTask DisposeAsync() => await ClearAsync();

    [Fact]
    public async Task A_check_reads_as_much_however_many_requests_are_open_or_closed_lately()
    {
        await OthersEraseAsync(10, closed: false);
        await OthersEraseAsync(10, closed: true);
        (IReadOnlyList<Guid> under, long few) = await AskAsync();
        under.ShouldBeEmpty();

        await OthersEraseAsync(500, closed: false);
        await OthersEraseAsync(500, closed: true);
        (under, long many) = await AskAsync();
        under.ShouldBeEmpty();

        many.ShouldBe(few);
        few.ShouldBe(1, "the answer about the key, and no audit row to hash");
    }

    [Fact]
    public async Task An_erased_subject_is_told_which_of_their_requests_count()
    {
        Guid closed = Guid.CreateVersion7();
        Guid lately = Guid.CreateVersion7();
        Guid open = Guid.CreateVersion7();
        await EraseAsync(closed, _subject);
        await EraseAsync(lately, _subject);
        await EraseAsync(open, _subject);
        await CloseAsync(closed, Now - PersonalDataErasure.ClockMargin - TimeSpan.FromHours(1));
        await CloseAsync(lately, Now - PersonalDataErasure.ClockMargin + TimeSpan.FromHours(1));
        await OthersEraseAsync(20, closed: false);

        (await AskAsync()).Under.ShouldBe(
            [lately, open],
            ignoreOrder: true,
            "a request that closed before the margin is not listed (ADR-139)");
    }

    [Fact]
    public async Task A_row_from_before_keys_is_still_found_by_its_hash()
    {
        Guid request = await RecordUnkeyedAsync();
        await OthersEraseAsync(20, closed: false);

        (IReadOnlyList<Guid> under, long read) = await AskAsync();

        under.ShouldBe([request]);
        read.ShouldBe(2, "the answer about the key, and the one row with none");
    }

    [Fact]
    public async Task A_subject_with_a_key_is_still_found_by_a_row_that_has_none()
    {
        // What a rollback leaves: a release without the column erased again under another request.
        Guid keyed = Guid.CreateVersion7();
        await EraseAsync(keyed, _subject);
        Guid unkeyed = await RecordUnkeyedAsync();

        (await AskAsync()).Under.ShouldBe([keyed, unkeyed], ignoreOrder: true);
    }

    [Fact]
    public async Task A_reissue_gives_a_row_from_before_keys_its_subjects_key()
    {
        Guid request = await RecordUnkeyedAsync();

        await EraseAsync(request, _subject);

        (await AskAsync()).Under.ShouldBe([request]);
        (await AskAsync(Guid.CreateVersion7())).Read.ShouldBe(1, "the row is no longer one everybody has to try");
    }

    [Fact]
    public async Task A_second_request_for_a_subject_keeps_one_key()
    {
        await EraseAsync(Guid.CreateVersion7(), _subject);
        await EraseAsync(Guid.CreateVersion7(), _subject);

        (await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM ordering.ErasedSubjectKeys")).ShouldBe(1);
    }

    private async Task EraseAsync(Guid request, Guid subject)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        Result<int> erased = await scope.ServiceProvider
            .GetRequiredService<IDispatcher>()
            .SendAsync(new ErasePersonalDataCommand(request, subject), Ct);

        erased.IsSuccess.ShouldBeTrue();
    }

    private Task CloseAsync(Guid request, DateTimeOffset closedAt) =>
        fixture.ExecuteAsync(
            "UPDATE ordering.PersonalDataErasures SET ClosedAt = {1} WHERE RequestId = {0}",
            request,
            closedAt);

    /// <summary>The subject's open row, as a release without the column writes it.</summary>
    private async Task<Guid> RecordUnkeyedAsync()
    {
        Guid request = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            """
            INSERT INTO ordering.PersonalDataErasures (RequestId, SubjectHash, Count, ErasedAt)
            VALUES ({0}, {1}, 0, {2});
            """,
            request,
            PersonalDataErasure.HashSubject(request, _subject),
            Now);

        return request;
    }

    /// <summary>Requests of other subjects, as the erasure leaves them.</summary>
    private Task OthersEraseAsync(int count, bool closed) =>
        fixture.ExecuteAsync(
            """
            INSERT INTO ordering.PersonalDataErasures
                (RequestId, SubjectHash, Count, ErasedAt, ClosedAt, SubjectKeyed)
            SELECT NEWID(), REPLICATE('0', 64), 0, {1}, CASE WHEN {2} = 1 THEN {1} END, 1
            FROM GENERATE_SERIES(1, {0});
            """,
            count,
            Now,
            closed);

    /// <summary>What an order placed now would carry, and how many rows the server returned to say so.</summary>
    private async Task<(IReadOnlyList<Guid> Under, long Read)> AskAsync(Guid? subject = null)
    {
        await using SqlConnection connection = new(fixture.ConnectionString) { StatisticsEnabled = true };
        await using OrderingDbContext db = new(
            new DbContextOptionsBuilder<OrderingDbContext>().UseSqlServer(connection).Options);

        IReadOnlyList<Guid> under = await new PersonalDataErasureRepository(
                db,
                new Caller(subject: null),
                new CustomerLockQueue())
            .RequestsErasingAsync(subject ?? _subject, Now, Ct);

        return (under, (long)connection.RetrieveStatistics()["SelectRows"]!);
    }

    private async Task ClearAsync()
    {
        await fixture.ExecuteAsync("DELETE FROM ordering.PersonalDataErasures;");
        await fixture.ExecuteAsync("DELETE FROM ordering.ErasedSubjectKeys;");
    }
}
