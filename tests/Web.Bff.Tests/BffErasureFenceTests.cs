using Common.Domain;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Web.Bff.Addresses;
using Xunit;

namespace Web.Bff.Tests;

/// <summary>A save reads the audit rows, and the erasure's deletes hold their range to the audit commit.</summary>
[Collection(nameof(BffIntegrationCollection))]
public sealed partial class BffErasureFenceTests(BffServiceFixture fixture) : IAsyncLifetime
{
    private static readonly Guid Subject = new("dddddddd-dddd-dddd-dddd-dddddddddddd");

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();
        await fixture.ExecuteAsync("DELETE FROM bff.PersonalDataErasures;");
    }

    public async ValueTask DisposeAsync() =>
        await fixture.ExecuteAsync("DELETE FROM bff.PersonalDataErasures;");

    [Fact]
    public async Task A_save_is_not_stamped_with_a_request_closed_beyond_the_margin()
    {
        Guid request = await RecordClosedErasureAsync(PersonalDataErasure.ClockMargin + TimeSpan.FromHours(1));

        await SaveAsync();

        (await StampAsync()).ShouldBe("[]", $"request {request} closed before the save, past the clocks' margin");
    }

    [Fact]
    public async Task A_save_is_stamped_with_a_request_closed_inside_the_margin()
    {
        Guid request = await RecordClosedErasureAsync(PersonalDataErasure.ClockMargin - TimeSpan.FromHours(1));

        await SaveAsync();

        (await StampAsync()).ShouldBe($"[\"{request}\"]", "the clocks may disagree by the margin, so the row counts");
    }

    private async Task<Guid> RecordClosedErasureAsync(TimeSpan closedAgo)
    {
        Guid request = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            """
            INSERT INTO bff.PersonalDataErasures (RequestId, SubjectHash, Count, ErasedAt, ClosedAt)
            VALUES ({0}, {1}, 0, {2}, {3})
            """,
            request,
            PersonalDataErasure.HashSubject(request, Subject),
            DateTimeOffset.UtcNow - closedAgo,
            DateTimeOffset.UtcNow - closedAgo);

        return request;
    }

    private async Task SaveAsync() =>
        (await fixture.Factory.Services.GetRequiredService<SavedAddressStore>().SaveAsync(
            Subject,
            Guid.CreateVersion7(),
            new SavedAddress("1 Test Street", null, "Testville", "T1", "KZ"),
            TestContext.Current.CancellationToken)).IsSuccess.ShouldBeTrue();

    private Task<string> StampAsync() =>
        fixture.ScalarAsync<string>(
            "SELECT Value = ErasedUnder FROM bff.SavedAddresses WHERE CustomerId = {0}",
            Subject);
}
