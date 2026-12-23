using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Shouldly;
using Xunit;
using TestAuthHandler = Catalog.TestSupport.TestAuthHandler;

namespace Platform.Composite.Tests;

/// <summary>ADR-226's composite host run as its entry point runs it: every host in one process, and an order
/// walked through them from the gateway.</summary>
[Collection(nameof(CompositeCollection))]
[Trait("Category", "Integration")]
public sealed partial class CompositeHostTests(CompositeWorld world)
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
    public void Each_Kestrel_endpoint_the_world_gives_a_host_is_a_loopback_one()
    {
        // Wider than loopback, a run stops at a workstation firewall's prompt, which nobody answers unattended.
        IConfigurationRoot configuration = world.Configuration();

        foreach (string host in CompositeHost.Named(configuration))
        {
            IConfiguration endpoints = CompositeHost.EndpointsOf(configuration, host);
            List<string> urls =
                [.. endpoints.GetSection("Kestrel:Endpoints").GetChildren().Select(endpoint => endpoint["Url"]!)];

            urls.ShouldNotBeEmpty(host);
            urls.ShouldAllBe(url => IPAddress.IsLoopback(IPAddress.Parse(BindingAddress.Parse(url).Host)), host);
        }
    }

    [Fact]
    public async Task Each_hosts_grpc_methods_and_its_routes_answer_on_their_own_ports()
    {
        ILookup<string, string> methods = world.Composite.Grpc.Methods.Values
            .ToLookup(method => method.Host, method => method.FullName);
        methods.Count.ShouldBeGreaterThan(1, "fewer than two hosts map a gRPC method, so the split is unread");

        foreach (IGrouping<string, string> host in methods)
        {
            IConfiguration endpoints = CompositeHost.EndpointsOf(world.Running, host.Key);
            Uri rest = new(endpoints["Kestrel:Endpoints:Rest:Url"]!);
            Uri grpc = new(endpoints["Kestrel:Endpoints:Grpc:Url"]!);

            // §13.5's liveness route, which every host maps.
            const string route = "/health/live";
            (await AskAsync(HttpMethod.Get, new Uri(rest, route), HttpVersion.Version11))
                .ShouldBe(HttpStatusCode.OK, host.Key);
            (await AskAsync(HttpMethod.Get, new Uri(grpc, route), HttpVersion.Version20))
                .ShouldBe(HttpStatusCode.NotFound, host.Key);

            foreach (string method in host)
            {
                (await AskAsync(HttpMethod.Post, new Uri(grpc, method), HttpVersion.Version20))
                    .ShouldNotBe(HttpStatusCode.NotFound, method);
                (await AskAsync(HttpMethod.Post, new Uri(rest, method), HttpVersion.Version11))
                    .ShouldBe(HttpStatusCode.NotFound, method);
            }
        }
    }

    // As a signed-in caller, since an anonymous one is refused before it is told a route is missing (ADR-030).
    private static async Task<HttpStatusCode> AskAsync(HttpMethod verb, Uri address, Version version)
    {
        using HttpClient client = new();
        using HttpRequestMessage request = new(verb, address)
        {
            Version = version,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
        request.Headers.Add(TestAuthHandler.UserHeader, Guid.CreateVersion7().ToString("D"));

        if (verb == HttpMethod.Post)
        {
            request.Content = new ByteArrayContent([]);
            request.Content.Headers.ContentType = new("application/grpc");
        }

        using HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        return response.StatusCode;
    }

    /// <summary>The walk under each value of <see cref="InProcessGrpc.EnabledKey"/>: the hops it makes are
    /// answered in process and none goes over the wire, or the reverse (ADR-227).</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_order_placed_at_the_gateway_is_despatched_and_its_buyer_told(bool inProcess)
    {
        IReadOnlyDictionary<(string Route, string Method), long> before = world.Counts.Snapshot();
        world.InProcess = inProcess;
        try
        {
            await WalkAsync();
        }
        finally
        {
            world.InProcess = true;
        }

        IReadOnlyDictionary<(string Route, string Method), long> after = world.Counts.Snapshot();
        string taken = inProcess ? InProcessGrpc.InProcessRoute : InProcessGrpc.WireRoute;
        string other = inProcess ? InProcessGrpc.WireRoute : InProcessGrpc.InProcessRoute;
        long Since(string route, string method) =>
            after.GetValueOrDefault((route, method)) - before.GetValueOrDefault((route, method));

        // The quote's read of Catalog and Shipping's read of Ordering, the two hops the walk cannot do without.
        Since(taken, InProcessParityTests.GetPrices).ShouldBeGreaterThan(0);
        Since(taken, InProcessParityTests.GetDeliveryAddress).ShouldBeGreaterThan(0);
        world.Composite.Grpc.Methods.Keys.Where(method => Since(other, method) != 0).ShouldBeEmpty();
    }

    private async Task WalkAsync()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        Guid customer = Guid.CreateVersion7();
        string mailbox = $"customer-{customer:N}@example.test";
        world.ContactAnswers(customer, mailbox);

        using HttpClient edge = world.Edge(customer, "catalog:write inventory:admin orders:write");

        Guid product = await world.PublishedAsync(edge, Currency);

        // §9.7's hop from the BFF to Catalog.
        HttpResponseMessage quoted = await edge.PostAsJsonAsync(
            "/bff/v1/checkout/quote",
            new { currency = Currency, lines = new[] { new { productId = product, quantity = 1 } } },
            ct);
        quoted.StatusCode.ShouldBe(HttpStatusCode.OK, await quoted.Content.ReadAsStringAsync(ct));

        Guid order = await CompositeWorld.PlacedAsync(edge, product, Currency);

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
    public void Each_hosts_bus_says_it_started_through_that_hosts_own_logger()
    {
        // What CompositeHost.Build clears the library's log context before each host for (ADR-226).
        List<string> started = world.BusLog
            .Where(entry => entry.Line.StartsWith(BusLines.Started, StringComparison.Ordinal))
            .Select(entry => entry.Host)
            .Order(StringComparer.Ordinal)
            .ToList();

        // A host with a bus is one given the broker, read from its own configuration and not from the library.
        List<string> buses = world.Composite.Hosts
            .Where(host => host.Value.Configuration.GetConnectionString("RabbitMq") is not null)
            .Select(host => host.Key)
            .Order(StringComparer.Ordinal)
            .ToList();

        buses.Count.ShouldBeGreaterThan(1, "fewer than two hosts have a bus, so nothing was compared");
        started.ShouldBe(buses);
    }

    [Fact]
    public async Task A_message_consumed_is_logged_through_the_host_that_consumed_it()
    {
        await world.SeededAsync();

        // The same clear, read where a message is consumed, long after any bus was built.
        List<IGrouping<string, string>> queues = [];
        DateTimeOffset until = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(30);
        while (queues.SelectMany(queue => queue).Distinct().Count() < 2 && DateTimeOffset.UtcNow < until)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);
            queues = world.BusLog
                .Select(entry => (entry.Host, Consumed: Consumed().Match(entry.Line)))
                .Where(entry => entry.Consumed.Success)
                .GroupBy(entry => entry.Consumed.Groups["queue"].Value, entry => entry.Host)
                .ToList();
        }

        queues.SelectMany(queue => queue).Distinct().Count()
            .ShouldBeGreaterThan(1, "fewer than two hosts logged a message consumed, so nothing was compared");

        // ADR-036 names a queue for the service that owns it, and a row for its Compose service, so the
        // queue's first word is in the name of the one host its lines may reach.
        foreach (IGrouping<string, string> queue in queues)
            queue.Distinct().ShouldAllBe(host => host.Contains(queue.Key.Split('-')[0], StringComparison.Ordinal));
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

    // MassTransit's line for a message a consumer has finished, which names the queue it came from.
    [GeneratedRegex(@"^RECEIVE rabbitmq://[^/]+/(?<queue>\S+) ")]
    private static partial Regex Consumed();
}
