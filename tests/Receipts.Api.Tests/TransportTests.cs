using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Microsoft.Extensions.DependencyInjection;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using Receipts.Infrastructure.Messaging;
using Receipts.TestSupport;
using Shouldly;
using Wolverine;
using Wolverine.Runtime;
using Xunit;
using MessagingRegistration = Receipts.Infrastructure.Messaging.DependencyInjection;

namespace Receipts.Api.Tests;

/// <summary>What Wolverine keeps of the topology and the parking §13.6 alerts on, and where it does not.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class TransportTests(ServiceFixture fixture) : IAsyncLifetime
{
    private const string Queue = MessagingRegistration.EventsQueue;

    private Neighbour _neighbour = null!;

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();
        await fixture.Factory.Services.GetRequiredService<BusStarter>().Started
            .WaitAsync(Poll.Budget, TestContext.Current.CancellationToken);
        _neighbour = await Neighbour.StartAsync(fixture);
    }

    public ValueTask DisposeAsync() => _neighbour.DisposeAsync();

    [Fact]
    public async Task Each_queue_is_bound_as_MassTransit_binds_it()
    {
        (await fixture.BindingsAsync(Queue)).Order().ShouldBe(new[]
        {
            "",
            Queue,
            "Common.Contracts.Ordering.V1:OrderCancelled",
            "Common.Contracts.Ordering.V2:OrderPacked",
            "Common.Contracts.Payments.V1:PaymentCaptured",
            "Common.Contracts.Payments.V1:PaymentRefunded"
        }.Order());
        (await fixture.BindingsAsync(MessagingRegistration.PrivacyQueue)).Order().ShouldBe(new[]
        {
            "",
            MessagingRegistration.PrivacyQueue,
            "Common.Contracts.Privacy.V1:PersonalDataDeleteClosed",
            "Common.Contracts.Privacy.V1:PersonalDataDeleteRequested"
        }.Order());
    }

    [Fact]
    public async Task A_message_with_no_consumer_is_parked_in_the_skipped_queue()
    {
        await _neighbour.SendAsync(Queue, new Unknown("x"), Guid.CreateVersion7());

        BasicGetResult parked = await TakeAsync($"{Queue}_skipped");

        Header(parked, "MT-Reason").ShouldBe("dead-letter");
        Encoding.UTF8.GetString(parked.Body.Span).ShouldContain(nameof(Unknown));
    }

    [Fact]
    public async Task An_event_through_another_types_exchange_is_refused_and_parked()
    {
        // ADR-191: the envelope says PaymentCaptured, the exchange is OrderPacked's.
        PaymentCaptured message = Samples.Captured(Guid.CreateVersion7());
        await _neighbour.SendAsync(Wire.ExchangeOf(typeof(OrderPacked)), message, message.MessageId);

        BasicGetResult parked = await TakeAsync($"{Queue}_skipped");

        parked.BasicProperties.MessageId.ShouldBe(message.MessageId.ToString());
        (await fixture.InboxAsync(message.MessageId)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_body_that_cannot_be_read_is_parked_in_the_error_queue_with_its_reason()
    {
        await using IConnection connection = await ConnectAsync();
        await using IChannel channel = await connection.CreateChannelAsync(
            cancellationToken: TestContext.Current.CancellationToken);
        await channel.BasicPublishAsync(Queue, "", "not json"u8.ToArray(), TestContext.Current.CancellationToken);

        BasicGetResult parked = await TakeAsync($"{Queue}_error");

        Encoding.UTF8.GetString(parked.Body.Span).ShouldBe("not json");
        Header(parked, "MT-Reason").ShouldBe("fault");
        Header(parked, "MT-Fault-ExceptionType").ShouldNotBeNullOrEmpty();
        Header(parked, "MT-Fault-InputAddress").ShouldEndWith($"/{Queue}");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_inbox_key_is_the_bodys_message_id_and_a_body_without_one_is_parked(bool named)
    {
        // As a hand would republish it: no message id among the broker's own properties (§9.5).
        PaymentCaptured message = Samples.Captured(Guid.CreateVersion7());
        JsonObject body = new()
        {
            ["messageType"] = new JsonArray($"urn:message:{Wire.ExchangeOf(typeof(PaymentCaptured))}"),
            ["message"] = JsonSerializer.SerializeToNode(message, JsonSerializerOptions.Web)
        };
        if (named)
            body["messageId"] = message.MessageId;

        await using IConnection connection = await ConnectAsync();
        await using IChannel channel = await connection.CreateChannelAsync(
            cancellationToken: TestContext.Current.CancellationToken);
        await channel.BasicPublishAsync(
            Queue,
            "",
            Encoding.UTF8.GetBytes(body.ToJsonString()),
            TestContext.Current.CancellationToken);

        if (named)
        {
            await Poll.UntilAsync(async () => (await fixture.InboxAsync(message.MessageId)).Count, 1);
            return;
        }

        Header(await TakeAsync($"{Queue}_error"), "MT-Reason").ShouldBe("fault");
        (await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM receipts.InboxMessages")).ShouldBe(0);
    }

    [Fact]
    public async Task An_event_that_keeps_failing_is_parked_after_the_ladder_and_leaves_no_inbox_row()
    {
        // Longer than its column, so each of the attempts fails as it commits.
        Guid order = Guid.CreateVersion7();
        PaymentCaptured message = Samples.Captured(order) with { Reference = new string('r', 5000) };
        await _neighbour.PublishAsync(message, TestContext.Current.CancellationToken);

        BasicGetResult parked = await TakeAsync($"{Queue}_error", TimeSpan.FromSeconds(100));

        parked.BasicProperties.MessageId.ShouldBe(message.MessageId.ToString());
        parked.BasicProperties.Persistent.ShouldBeTrue();
        Header(parked, "MT-Reason").ShouldBe("fault");
        Header(parked, "MT-Fault-RetryCount").ShouldBe("5");
        (await fixture.InboxAsync(message.MessageId)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Wolverines_own_publish_returns_as_if_it_had_sent_what_the_broker_refused()
    {
        // Why BrokerSends exists: the exchange is outside the account's grant, and the call still returns.
        IWolverineRuntime runtime = fixture.Factory.Services.GetRequiredService<IWolverineRuntime>();
        Uri refused = new("rabbitmq://exchange/not-ours");

        await new Wolverine.Runtime.MessageBus(runtime)
            .EndpointFor(refused)
            .SendAsync(new Unknown("x"))
            .AsTask()
            .WaitAsync(Poll.Budget, TestContext.Current.CancellationToken);

        using CancellationTokenSource patience = new(TimeSpan.FromSeconds(20));
        Exception refusal = await Should.ThrowAsync<Exception>(() => fixture.Factory.Services
            .GetRequiredService<BrokerSends>()
            .SendAsync("not-ours", () => new Envelope { Data = [1] }, patience.Token));
        refusal.ShouldNotBeAssignableTo<OperationCanceledException>("a refusal is not an outage to wait out");
    }

    [Fact]
    public async Task The_default_exchange_wolverine_dead_letters_through_is_outside_the_grant()
    {
        // On definitions.json's own write, not the harness's wider one: neither names amq.default (ADR-036).
        await using IConnection connection = await ConnectAsync();
        await using IChannel channel = await connection.CreateChannelAsync(
            new CreateChannelOptions(true, true),
            TestContext.Current.CancellationToken);

        Exception failure = await Should.ThrowAsync<Exception>(async () =>
        {
            await channel.BasicPublishAsync(
                "", $"{Queue}_error", "x"u8.ToArray(), TestContext.Current.CancellationToken);
        });

        failure.ToString().ShouldContain("amq.default");
    }

    public sealed record Unknown(string Text);

    private async Task<IConnection> ConnectAsync()
    {
        ConnectionFactory factory = new() { Uri = new Uri(fixture.Broker) };
        return await factory.CreateConnectionAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Takes the one message a queue is given, so the next test starts from an empty one.</summary>
    private async Task<BasicGetResult> TakeAsync(string queue, TimeSpan? within = null)
    {
        await using IConnection connection = await ConnectAsync();
        await using IChannel channel = await connection.CreateChannelAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        DateTimeOffset deadline = DateTimeOffset.UtcNow + (within ?? TimeSpan.FromSeconds(20));
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await channel.BasicGetAsync(queue, true, TestContext.Current.CancellationToken) is { } taken)
                return taken;

            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        }

        throw new TimeoutException($"Nothing reached {queue}.");
    }

    private static string? Header(BasicGetResult message, string name) =>
        message.BasicProperties.Headers?.TryGetValue(name, out object? value) == true && value is byte[] text
            ? Encoding.UTF8.GetString(text)
            : null;
}
