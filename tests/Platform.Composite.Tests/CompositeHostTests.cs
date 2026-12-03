using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Shouldly;
using Xunit;

namespace Platform.Composite.Tests;

/// <summary>ADR-226's composite host run as its entry point runs it: every host in one process, and an order
/// walked through them from the gateway.</summary>
[Collection(nameof(CompositeCollection))]
[Trait("Category", "Integration")]
public sealed class CompositeHostTests(CompositeWorld world)
{
    private const string Currency = "EUR";

    private static readonly TimeSpan Projected = TimeSpan.FromSeconds(60);

    /// <summary>The deadline deploy/compose/walk-an-order.sh allows the same walk.</summary>
    private static readonly TimeSpan Despatched = TimeSpan.FromSeconds(120);

    [Fact]
    public async Task Every_host_in_the_table_is_ready_in_the_one_process()
    {
        CompositeHost.Named(world.Running).ShouldBe(HostTable.All.Select(row => row.Key));

        (await CompositeHost.ProbeAsync(world.Running)).ShouldBe(0);
    }

    [Fact]
    public async Task An_order_placed_at_the_gateway_is_despatched_and_its_buyer_told()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid customer = Guid.CreateVersion7();
        string mailbox = $"customer-{customer:N}@example.test";
        world.ContactAnswers(customer, mailbox);

        using HttpClient edge = world.Edge(customer, "catalog:write inventory:admin orders:write");

        HttpResponseMessage published = await edge.PostAsJsonAsync(
            "/api/v1/catalog/products",
            new
            {
                commandId = Guid.CreateVersion7(),
                name = "Walnut desk lamp",
                imageKey = (string?)null,
                amount = 19.90m,
                currency = Currency
            },
            ct);
        published.EnsureSuccessStatusCode();
        Guid product = await published.Content.ReadFromJsonAsync<Guid>(ct);

        (await edge.PutAsJsonAsync($"/api/v1/inventory/stock/{product}", new { onHand = 10 }, ct))
            .EnsureSuccessStatusCode();

        // Catalog's event crossing the broker to Ordering, each under its own account (ADR-036).
        await UntilAsync(
            () => world.AnyAsync("Ordering", "SELECT 1 FROM ordering.ProductPrices WHERE ProductId = @p0", product),
            Projected,
            "the product's price reaching Ordering");

        // §9.7's hop from the BFF to Catalog, on the port the defaults file gives the client.
        HttpResponseMessage quoted = await edge.PostAsJsonAsync(
            "/bff/v1/checkout/quote",
            new { currency = Currency, lines = new[] { new { productId = product, quantity = 1 } } },
            ct);
        quoted.StatusCode.ShouldBe(System.Net.HttpStatusCode.OK, await quoted.Content.ReadAsStringAsync(ct));

        HttpResponseMessage placed = await edge.PostAsJsonAsync(
            "/api/v1/orders",
            new
            {
                commandId = Guid.CreateVersion7(),
                items = new[] { new { productId = product, quantity = 1 } },
                shippingAddress = new
                {
                    line1 = "1 Test Street",
                    line2 = (string?)null,
                    city = "Almaty",
                    postalCode = "050000",
                    country = "KZ"
                },
                currency = Currency
            },
            ct);
        placed.IsSuccessStatusCode.ShouldBeTrue(await placed.Content.ReadAsStringAsync(ct));
        Guid order = await placed.Content.ReadFromJsonAsync<Guid>(ct);

        // The buyer's read, as walk-an-order.sh watches it: the saga, both workers and the BFF's projection behind it,
        // and ADR-052's read from Shipping to Ordering on the way.
        string? last = null;
        await UntilAsync(
            async () =>
            {
                last = await StatusAsync(edge, order, ct);

                return last is "dispatched" or "delivered";
            },
            Despatched,
            () => $"the order despatched on the buyer's read, which last said '{last}'");

        await UntilAsync(
            async () => (await world.Relay.MessagesAsync(ct)).Any(mail => mail.To.Any(to => to.Address == mailbox)),
            Projected,
            "a notice reaching the buyer's mailbox");
    }

    [Fact]
    public async Task A_host_that_stops_stops_every_other_and_the_process_exits_non_zero()
    {
        // Two hosts that hold no queue, so the world's own are the only consumers.
        IConfigurationRoot configuration = world.Configuration("notifications-api", "gateway");
        await using CompositeHost composite = CompositeWorld.Build(configuration);

        Task<int> run = composite.RunAsync(TestContext.Current.CancellationToken);
        await CompositeWorld.ReadyAsync(configuration, run);

        composite.Hosts["notifications-api"].Lifetime.StopApplication();

        (await run.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken)).ShouldBe(1);
        composite.Hosts["gateway"].Lifetime.ApplicationStopped.IsCancellationRequested.ShouldBeTrue();
    }

    [Fact]
    public async Task A_stop_that_was_asked_for_stops_every_host_and_exits_zero()
    {
        IConfigurationRoot configuration = world.Configuration("notifications-api", "gateway");
        await using CompositeHost composite = CompositeWorld.Build(configuration);
        using CancellationTokenSource shutdown = new();

        Task<int> run = composite.RunAsync(shutdown.Token);
        await CompositeWorld.ReadyAsync(configuration, run);

        await shutdown.CancelAsync();

        (await run.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken)).ShouldBe(0);
        composite.Hosts.Values.ShouldAllBe(host => host.Lifetime.ApplicationStopped.IsCancellationRequested);
    }

    // A string: before the projection has the order the answer is a problem, whose status is a number.
    private static async Task<string?> StatusAsync(HttpClient edge, Guid order, CancellationToken ct)
    {
        Uri read = new($"/bff/v1/orders/{order}", UriKind.Relative);
        using HttpResponseMessage answer = await edge.GetAsync(read, ct);
        if (!answer.IsSuccessStatusCode)
            return null;

        using JsonDocument body = JsonDocument.Parse(await answer.Content.ReadAsStringAsync(ct));

        return body.RootElement.TryGetProperty("status", out JsonElement status) &&
            status.ValueKind == JsonValueKind.String
                ? status.GetString()
                : null;
    }

    private static Task UntilAsync(Func<Task<bool>> predicate, TimeSpan deadline, string what) =>
        UntilAsync(predicate, deadline, () => what);

    private static async Task UntilAsync(Func<Task<bool>> predicate, TimeSpan deadline, Func<string> what)
    {
        DateTimeOffset until = DateTimeOffset.UtcNow + deadline;
        while (!await predicate())
        {
            if (DateTimeOffset.UtcNow >= until)
                throw new TimeoutException($"{what()} did not hold within {deadline}.");

            await Task.Delay(TimeSpan.FromMilliseconds(250), TestContext.Current.CancellationToken);
        }
    }
}
