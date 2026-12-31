using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Shouldly;
using Xunit;
using TestAuthHandler = Catalog.TestSupport.TestAuthHandler;

namespace Platform.Composite.Tests;

/// <summary>ADR-226's composite host run as its entry point runs it: every host in one process.</summary>
[Collection(nameof(CompositeCollection))]
[Trait("Category", "Integration")]
public sealed partial class CompositeHostTests(CompositeWorld world)
{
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
        methods.Select(host => host.Key).ShouldBe(
            CompositeHost.Named(world.Running).Where(host =>
                CompositeHost.EndpointsOf(world.Running, host)["Kestrel:Endpoints:Grpc:Url"] is not null),
            ignoreOrder: true,
            "the hosts that map a gRPC method are not those given a port for one");
        methods.ShouldNotBeEmpty("no host maps a gRPC method, so the split is unread");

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

        // The BFF alone hears of a product in a tree with neither service that keeps its own copy of one.
        int hearing = HostTable.All.Any(row => row.Key is "ordering-api" or "inventory-api") ? 2 : 1;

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
    public async Task A_host_that_stops_stops_every_other_and_the_process_exits_non_zero()
    {
        IConfigurationRoot configuration = world.Configuration(CompositeWorld.Second, "gateway");
        await using CompositeHost composite = CompositeWorld.Build(configuration);

        Task<int> run = composite.RunAsync(TestContext.Current.CancellationToken);
        await CompositeWorld.ReadyAsync(configuration, run);

        composite.Hosts[CompositeWorld.Second].Lifetime.StopApplication();

        (await run.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken)).ShouldBe(1);
        composite.Hosts["gateway"].Lifetime.ApplicationStopped.IsCancellationRequested.ShouldBeTrue();
    }

    [Fact]
    public async Task A_stop_that_was_asked_for_stops_every_host_and_exits_zero()
    {
        IConfigurationRoot configuration = world.Configuration(CompositeWorld.Second, "gateway");
        await using CompositeHost composite = CompositeWorld.Build(configuration);
        using CancellationTokenSource shutdown = new();

        Task<int> run = composite.RunAsync(shutdown.Token);
        await CompositeWorld.ReadyAsync(configuration, run);

        await shutdown.CancelAsync();

        (await run.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken)).ShouldBe(0);
        composite.Hosts.Values.ShouldAllBe(host => host.Lifetime.ApplicationStopped.IsCancellationRequested);
    }

    // MassTransit's line for a message a consumer has finished, which names the queue it came from.
    [GeneratedRegex(@"^RECEIVE rabbitmq://[^/]+/(?<queue>\S+) ")]
    private static partial Regex Consumed();
}
