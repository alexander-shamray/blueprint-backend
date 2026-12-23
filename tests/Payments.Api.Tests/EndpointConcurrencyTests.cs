using System.Text.Json;
using System.Text.RegularExpressions;
using MassTransit;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Payments.Infrastructure.Messaging;
using Payments.TestSupport;
using Shouldly;
using Xunit;
using MessagingRegistration = Payments.Infrastructure.Messaging.DependencyInjection;

namespace Payments.Api.Tests;

/// <summary>ADR-218's bound: each endpoint's in-flight messages, and their sum against the connection pool.</summary>
public sealed partial class EndpointConcurrencyTests
{
    /// <summary>The share of the pool the endpoints may hold; the rest is the outbox's, the API's and the probes'.
    /// </summary>
    private const double EndpointShareOfPool = 0.5;

    private static readonly (string Queue, int Limit)[] Stated =
    [
        (MessagingRegistration.EventsQueue, MessagingRegistration.ProviderEndpointConcurrency),
        (MessagingRegistration.AmendmentsQueue, MessagingRegistration.AmendmentsEndpointConcurrency),
        (MessagingRegistration.CommandsQueue, MessagingRegistration.ProviderEndpointConcurrency),
        (MessagingRegistration.PrivacyQueue, MessagingRegistration.PrivacyEndpointConcurrency)
    ];

    public static TheoryData<string, int> Endpoints => new(Stated);

    [Theory]
    [MemberData(nameof(Endpoints))]
    public async Task Each_endpoint_prefetches_and_runs_no_more_than_its_stated_limit(string queue, int limit)
    {
        // The bus's own probe, so the claim is what MassTransit built rather than what the helper meant to set.
        JsonElement transport = (await ReceiveTransportsAsync())[queue];

        transport.GetProperty("prefetchCount").GetInt32().ShouldBe(
            limit,
            "MassTransit's default prefetch grows with the host's cores, which is the bound ADR-218 removes");
        transport.GetProperty("concurrentMessageLimit").GetInt32().ShouldBe(limit);
    }

    [Fact]
    public async Task The_endpoints_together_hold_no_more_than_their_share_of_the_pool()
    {
        // One connection per message, as the inbox writes through the handler's own DbContext (§9.5).
        int held = (await ReceiveTransportsAsync()).Values
            .Sum(transport => transport.GetProperty("concurrentMessageLimit").GetInt32());

        held.ShouldBeLessThanOrEqualTo(
            (int)(ComposePoolSize() * EndpointShareOfPool),
            "a slow provider holds each of these connections for the whole provider hop (ADR-218)");
    }

    [Fact]
    public async Task Every_endpoint_the_bus_builds_is_one_this_suite_states_a_limit_for()
    {
        // A further endpoint would take a pool share no limit above was stated for.
        (await ReceiveTransportsAsync()).Keys
            .ShouldBe(Stated.Select(endpoint => endpoint.Queue), ignoreOrder: true);
    }

    /// <summary>The pool <c>payments-api</c> runs with under §14.1's defaults, each <c>${…:-…}</c> taken.</summary>
    private static int ComposePoolSize()
    {
        string file = Path.Combine(SimulatorMappings.RepositoryRoot(), "deploy", "compose", "services", "payments.yml");
        Match line = ComposeConnection().Match(File.ReadAllText(file));
        line.Success.ShouldBeTrue($"{file} names no ConnectionStrings__Payments");

        string connection = line.Groups["value"].Value;
        while (DefaultedVariable().IsMatch(connection))
            connection = DefaultedVariable().Replace(connection, match => match.Groups["default"].Value);

        return new SqlConnectionStringBuilder(connection).MaxPoolSize;
    }

    /// <summary>Each receive endpoint's transport, by queue, from a bus built but never started; the bus's own
    /// temporary endpoint is left out, as it consumes no message the registration binds.</summary>
    private static async Task<Dictionary<string, JsonElement>> ReceiveTransportsAsync()
    {
        ServiceCollection services = new();
        services.AddMassTransitMessaging(new ConfigurationBuilder()
            .AddInMemoryCollection([
                new KeyValuePair<string, string?>(
                    "ConnectionStrings:RabbitMq",
                    "amqp://guest:guest@payments-rabbit.invalid:5672")
            ])
            .Build());
        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);

        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(provider
            .GetRequiredService<IBusControl>()
            .GetProbeResult(TestContext.Current.CancellationToken)
            .Results));

        JsonElement bus = document.RootElement.GetProperty("bus");
        string busQueue = new Uri(bus.GetProperty("address").GetString()!).AbsolutePath.Trim('/');

        return bus.GetProperty("host").GetProperty("receiveEndpoint")
            .EnumerateArray()
            .Select(endpoint => endpoint.GetProperty("receiveTransport").Clone())
            .Where(transport => transport.GetProperty("queueName").GetString() != busQueue)
            .ToDictionary(transport => transport.GetProperty("queueName").GetString()!);
    }

    [GeneratedRegex("""ConnectionStrings__Payments:\s*"(?<value>[^"]+)"\r?$""", RegexOptions.Multiline)]
    private static partial Regex ComposeConnection();

    [GeneratedRegex(@"\$\{[A-Z_]+:-(?<default>[^${}]*)\}")]
    private static partial Regex DefaultedVariable();
}
