using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Web.Bff.Tests;

/// <summary>A disposed host is collected, so the suite does not hold one for every test that built one.</summary>
public sealed class DisposedHostTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_disposed_host_is_collected()
    {
        WeakReference bff = await DisposedAsync(() => new BffFactory());
        WeakReference assistant = await DisposedAsync(() => new AssistantFactory());

        (await IsCollectedAsync(bff)).ShouldBeTrue("the BFF's disposed host is still reachable");
        (await IsCollectedAsync(assistant)).ShouldBeTrue("the assistant's disposed host is still reachable");
    }

    // A method of its own and not inlined, so no local of the test's holds the factory.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> DisposedAsync(Func<BffFactory> create)
    {
        await using BffFactory factory = create();
        using HttpClient client = factory.CreateClient();
        using HttpResponseMessage response = await client.GetAsync("/health/live", Ct);
        response.EnsureSuccessStatusCode();

        // As a hop does: a handler's expiry timer holds the host too, for longer than the patience above.
        using HttpClient hop = factory.Services.GetRequiredService<IHttpClientFactory>().CreateClient();

        return new WeakReference(factory);
    }

    // Polled, as work the host started may take a moment to unwind after the dispose.
    private static async Task<bool> IsCollectedAsync(WeakReference host)
    {
        long started = TimeProvider.System.GetTimestamp();

        while (host.IsAlive && TimeProvider.System.GetElapsedTime(started) < Patience)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            await Task.Delay(TimeSpan.FromMilliseconds(100), Ct);
        }

        return !host.IsAlive;
    }
}
