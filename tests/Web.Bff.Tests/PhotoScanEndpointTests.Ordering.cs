// Removed with: Ordering
using System.Text.Json;
using Common.Assistant.Providers;
using Grpc.Core;
using Shouldly;
using Web.Bff.Assistant;
using Web.Bff.TestSupport;
using Xunit;

namespace Web.Bff.Tests;

/// <summary>The scan over the host's own read of Ordering's profile, by ADR-365's hop.</summary>
public sealed partial class PhotoScanEndpointTests
{
    [Fact]
    public async Task Ordering_s_list_is_what_the_scan_looks_for_but_for_a_product_they_stopped_buying()
    {
        await using StubOrdering ordering = new();
        Lists(ordering, "Eggs", "stocked");
        Lists(ordering, "Old cheese", "lapsed");

        JsonElement view = await ScanAsync(ordering);

        view.GetProperty("regularPurchases").GetString().ShouldBe("read");
        Names(view, "regularNotSeen").ShouldBe(["Eggs"]);
    }

    [Fact]
    public async Task Ordering_is_asked_once_as_the_customer_and_a_switched_off_list_is_said()
    {
        await using StubOrdering ordering = new() { Recorded = false };

        JsonElement view = await ScanAsync(ordering);

        view.GetProperty("regularPurchases").GetString().ShouldBe("switched_off");
        ordering.Calls.ShouldHaveSingleItem().Authorization.ShouldBe(CallerHeader);
    }

    [Fact]
    public async Task Ordering_failing_leaves_a_scan_that_still_finds_products()
    {
        await using StubOrdering ordering = new();

        for (int attempt = 0; attempt <= AssistantHop.Budget.MaxRetryAttempts; attempt++)
            ordering.FailNextWith.Enqueue(StatusCode.Internal);

        JsonElement view = await ScanAsync(ordering);

        view.GetProperty("regularPurchases").GetString().ShouldBe("unavailable");
        Names(view, "found").ShouldBe(["Butter"]);
    }

    /// <summary>A scan of one frame that shows butter, over this stub.</summary>
    private async Task<JsonElement> ScanAsync(StubOrdering ordering)
    {
        await ordering.InitializeAsync();
        await using AssistantFactory factory =
            new(On, Setting(nameof(AssistantOptions.PhotoRetentionDays), "30")) { OrderingAddress = ordering.Address };
        using HttpClient client = As(factory, _customer);
        factory.Provider.Then(Report("done", [], ("Butter", 0)), new RoundEnd(ProviderStop.Done));

        return await ReadAsync(client, await OpenAsync(client));
    }

    private static void Lists(StubOrdering ordering, string name, string supply) =>
        ordering.Holds(
            new StubPurchase(
                Guid.CreateVersion7().ToString(),
                name,
                supply,
                "1",
                DateTimeOffset.UtcNow.AddDays(-9),
                DateTimeOffset.UtcNow));
}
