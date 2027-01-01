// Removed with: Catalog
using System.Text.RegularExpressions;
using Shouldly;
using Xunit;

namespace Platform.Composite.Tests;

/// <summary>What the hosts log of the product Catalog publishes.</summary>
public sealed partial class CompositeHostTests
{
    [Fact]
    public async Task A_message_consumed_is_logged_through_the_host_that_consumed_it()
    {
        await world.SeededAsync();

        // Ordering hears of a product, and the BFF with it; Catalog hears of the stock Inventory gives it.
        int hearing = HostTable.All.Any(row => row.Key == "ordering-api") ? 2
            : HostTable.All.Any(row => row.Key == "inventory-api") ? 1
            : 0;

        // The same clear, read where a message is consumed, long after any bus was built.
        List<IGrouping<string, string>> queues = [];
        DateTimeOffset until = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(30);
        while (queues.SelectMany(queue => queue).Distinct().Count() < hearing && DateTimeOffset.UtcNow < until)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);
            queues = world.BusLog
                .Select(entry => (entry.Host, Consumed: Consumed().Match(entry.Line)))
                .Where(entry => entry.Consumed.Success)
                .GroupBy(entry => entry.Consumed.Groups["queue"].Value, entry => entry.Host)
                .ToList();
        }

        queues.SelectMany(queue => queue).Distinct().Count()
            .ShouldBeGreaterThanOrEqualTo(hearing, "too few hosts logged a message consumed to compare");

        // ADR-036 names a queue for the service that owns it, and a row for its Compose service, so the
        // queue's first word is in the name of the one host its lines may reach.
        foreach (IGrouping<string, string> queue in queues)
            queue.Distinct().ShouldAllBe(host => host.Contains(queue.Key.Split('-')[0], StringComparison.Ordinal));
    }

    [Fact]
    public void Catalogs_host_maps_a_gRPC_method_so_the_split_is_read() =>
        world.Composite.Grpc.Methods.Values.ShouldContain(method => method.Host == "catalog-api");

    // MassTransit's line for a message a consumer has finished, which names the queue it came from.
    [GeneratedRegex(@"^RECEIVE rabbitmq://[^/]+/(?<queue>\S+) ")]
    private static partial Regex Consumed();
}
