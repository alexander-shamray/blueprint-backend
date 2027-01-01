using Common.Contracts.Privacy.V1;
using Common.Infrastructure.Messaging;
using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Shouldly;
using Web.Bff.Messaging;
using Xunit;

namespace Web.Bff.Tests;

/// <summary>The production helper composes under the in-memory transport the harness swaps in.</summary>
public sealed partial class MessagingRegistrationTests
{
    /// <summary>§11.7's erasure request, which every holder consumes (ADR-092), and Privacy's close of it (ADR-139);
    /// neither is a projection event.</summary>
    private static readonly Type[] Erasure = [typeof(PersonalDataDeleteRequested), typeof(PersonalDataDeleteClosed)];

    private static readonly TimeSpan HarnessInactivityTimeout = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan HarnessTestTimeout = TimeSpan.FromSeconds(60);

    private static IConfiguration Configuration(string? rabbitConnectionString = BffFactory.UnreachableBroker) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(rabbitConnectionString is null
                ? []
                : [new KeyValuePair<string, string?>("ConnectionStrings:RabbitMq", rabbitConnectionString)])
            .Build();

    static partial void AddOrderEvents(List<Type> events);

    /// <summary>The events the production registration adds an <see cref="IntegrationEventConsumer{T}"/> for.</summary>
    private static Type[] RegisteredEvents()
    {
        ServiceCollection services = new();

        services.AddMassTransitMessaging(Configuration());

        return
        [
            .. services
                .SelectMany(d => new[] { d.ServiceType, d.ImplementationType })
                .OfType<Type>()
                .Where(t => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IntegrationEventConsumer<>))
                .Select(t => t.GenericTypeArguments[0])
                .Distinct()
        ];
    }

    public sealed record ProbeMessage(Guid Id);

    public sealed class ProbeConsumer : IConsumer<ProbeMessage>
    {
        public Task Consume(ConsumeContext<ProbeMessage> context) => Task.CompletedTask;
    }

    [Fact]
    public async Task Publish_reaches_a_consumer_with_the_transport_swapped_for_in_memory()
    {
        ServiceCollection services = new();
        services.AddMassTransitMessaging(Configuration());
        services.AddMassTransitTestHarness(x => x
            .SetTestTimeouts(HarnessTestTimeout, HarnessInactivityTimeout)
            .AddConsumer<ProbeConsumer>());

        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        ITestHarness harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();

        var id = Guid.CreateVersion7();
        await harness.Bus.Publish(new ProbeMessage(id), TestContext.Current.CancellationToken);

        (await harness.Consumed.Any<ProbeMessage>(
            m => m.Context.Message.Id == id,
            TestContext.Current.CancellationToken)).ShouldBeTrue(
            "the helper's registrations did not compose with the consumer bindings");
    }

    [Fact]
    public void Registration_adds_the_bus_and_its_hosted_service()
    {
        ServiceCollection services = new();

        services.AddMassTransitMessaging(Configuration());

        services.ShouldContain(d => d.ServiceType == typeof(IBus));
        services.ShouldContain(
            d => d.ServiceType == typeof(IHostedService),
            "MassTransit starts the bus from a hosted service; without it the registration is inert");
    }

    [Fact]
    public void Every_event_in_the_bff_row_is_registered()
    {
        // Registered only; the binding is a separate claim, provable only against a real queue.
        List<Type> row = [.. Erasure];
        AddOrderEvents(row);

        RegisteredEvents().ShouldBe(
            row,
            ignoreOrder: true,
            "an event in the BFF's Consumes cell has no AddConsumer, or a consumer is bound by no test");
    }

    [Fact]
    public void Usage_telemetry_is_disabled_by_the_production_registration_alone()
    {
        ServiceCollection services = new();
        services.AddMassTransitMessaging(Configuration());

        using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);

        provider
            .GetRequiredService<IOptions<UsageTelemetryOptions>>()
            .Value.Enabled.ShouldBeFalse("§13.2 owns this platform's telemetry, and none of it leaves silently");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_missing_or_blank_connection_string_fails_at_registration_naming_the_key(string? value)
    {
        ServiceCollection services = new();

        InvalidOperationException exception = Should.Throw<InvalidOperationException>(() =>
            services.AddMassTransitMessaging(Configuration(rabbitConnectionString: value)));

        exception.Message.ShouldContain("ConnectionStrings:RabbitMq");
    }
}
