using System.Runtime.CompilerServices;
using Common.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Web.Bff.Tests;

/// <summary>A disposed host is collected, so the suite does not hold one for every test that built one.</summary>
public sealed class DisposedHostTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_disposed_host_is_collected()
    {
        WeakReference bff = await DisposedAsync(() => new BffFactory());
        WeakReference assistant = await DisposedAsync(() => new AssistantFactory());

        (await DisposedHost.IsCollectedAsync(bff, Ct)).ShouldBeTrue("the BFF's host is still reachable");
        (await DisposedHost.IsCollectedAsync(assistant, Ct)).ShouldBeTrue("the assistant's host is still reachable");
    }

    // A method of its own and not inlined, so no local of the test's holds the factory.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> DisposedAsync(Func<BffFactory> create)
    {
        await using BffFactory factory = create();
        using HttpClient client = factory.CreateClient();
        using HttpResponseMessage response = await client.GetAsync("/health/live", Ct);
        response.EnsureSuccessStatusCode();

        // As a hop does, where the host has one: a handler's expiry timer holds the host too, for longer than the
        // wait's patience.
        using HttpClient? hop = factory.Services.GetService<IHttpClientFactory>()?.CreateClient();

        return new WeakReference(factory);
    }
}
