using Common.Application;
using Common.Infrastructure.Idempotency;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Xunit;
using static Common.TestSupport.PurgeRows;

namespace Common.TestSupport;

/// <summary>§8.5's marker purge, asking the service's own claim store what is still held (ADR-039).</summary>
/// <remarks>Each service with Redis derives one in its own collection (ADR-265).</remarks>
public abstract class ClaimedMarkerPurgeTests<TFactory, TEntryPoint, TDbContext>(
    ServiceFixture<TFactory, TEntryPoint, TDbContext> fixture) : IAsyncLifetime
    where TFactory : WebApplicationFactory<TEntryPoint>
    where TEntryPoint : class
    where TDbContext : DbContext
{
    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);

        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_marker_whose_claim_is_still_held_survives_however_old_the_row_is()
    {
        // The pass asking the store that owns the claim keeps this row, not the window (ADR-039).
        string key = Key();

        await fixture.StageIdempotencyMarkersAsync(new IdempotencyMarker(key, LongAgo));

        string? claim = await fixture.IdempotencyClaims.TryClaimAsync(
            key,
            IdempotencyRetention.Window,
            TestContext.Current.CancellationToken);

        claim.ShouldNotBeNull("the key is this test's own, so nothing else can be holding it");

        (await fixture.PurgeRetentionAsync()).Idempotency.ShouldBe(
            0,
            "the claim behind this key is still live, so the row that refuses its retry may not go");

        // The table as well as the count, since deleting and miscounting is a different defect.
        (await fixture.IdempotencyMarkersAsync()).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task The_same_row_goes_once_the_claim_behind_it_has_been_released()
    {
        // The companion: only the claim differs, so a pass that stopped deleting markers fails here.
        string key = Key();

        await fixture.StageIdempotencyMarkersAsync(new IdempotencyMarker(key, LongAgo));

        string? claim = await fixture.IdempotencyClaims.TryClaimAsync(
            key,
            IdempotencyRetention.Window,
            TestContext.Current.CancellationToken);

        claim.ShouldNotBeNull();

        await fixture.IdempotencyClaims.ReleaseAsync(
            key,
            claim,
            TestContext.Current.CancellationToken);

        (await fixture.PurgeRetentionAsync()).Idempotency.ShouldBe(1);

        (await fixture.IdempotencyMarkersAsync()).ShouldBeEmpty();
    }
}
