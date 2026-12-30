using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Contracts.Payments.V1;
using Common.Contracts.Privacy.V1;
using Common.Infrastructure.Outbox;
using MassTransit;
using MassTransit.Middleware;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Receipts.Infrastructure.Messaging;
using Shouldly;
using Wolverine.Runtime;
using Xunit;

namespace Receipts.Api.Tests;

/// <summary>What the production helper registers, with no broker behind it.</summary>
public class MessagingRegistrationTests
{
    /// <summary>Unresolvable, so a test reaching for the real transport fails (§12.4).</summary>
    private static IConfiguration Configuration(
        string? rabbitConnectionString = "amqp://guest:guest@receipts-rabbit.invalid:5672") =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(rabbitConnectionString is null
                ? []
                : [new KeyValuePair<string, string?>("ConnectionStrings:RabbitMq", rabbitConnectionString)])
            .Build();

    [Fact]
    public void Registration_adds_the_bus_and_the_one_hosted_service_that_starts_it()
    {
        // Descriptors, not a built provider, which is a heavier claim than this test makes.
        ServiceCollection services = new();

        services.AddHealthChecks();
        int before = services.Count(d => d.ServiceType == typeof(IHostedService));

        services.AddWolverineMessaging(Configuration());

        services.ShouldContain(d => d.ServiceType == typeof(IWolverineRuntime));
        services.ShouldContain(d => d.ServiceType == typeof(IBrokerPublisher));
        services.Count(d => d.ServiceType == typeof(IHostedService)).ShouldBe(
            before + 1,
            "BusStarter alone: Wolverine's own start would refuse a host whose broker is down");
    }

    [Fact]
    public void Every_event_in_the_consumes_column_is_registered()
    {
        ServiceCollection services = new();

        services.AddWolverineMessaging(Configuration());

        Type[] consumers =
        [
            typeof(EventConsumer<OrderPacked>),
            typeof(EventConsumer<OrderCancelled>),
            typeof(EventConsumer<PaymentCaptured>),
            typeof(EventConsumer<PaymentRefunded>),

            // §11.7's erasure request and its close, which every holder of personal data consumes (ADR-092).
            typeof(EventConsumer<PersonalDataDeleteRequested>),
            typeof(EventConsumer<PersonalDataDeleteClosed>)
        ];
        foreach (Type consumer in consumers)
        {
            services.ShouldContain(
                d => d.ServiceType == consumer,
                $"{consumer.Name} is in §3.2's Consumes column and has no Consumes");
        }
    }

    [Fact]
    public void The_ladder_is_the_one_MassTransit_was_given()
    {
        RetryPolicy.Standard.Select(delay => delay.TotalSeconds).ShouldBe([3, 5, 9, 17, 33]);

        // MassTransit's own policy on the same four figures, whose steps carry a jitter, so read over many of them.
        const int samples = 500;
        double[] theirs = new double[RetryPolicy.RetryLimit];
        InvalidOperationException failure = new();

        for (int sample = 0; sample < samples; sample++)
        {
            using RetryPolicyContext<Attempt> policy = Retry
                .Exponential(
                    RetryPolicy.RetryLimit,
                    RetryPolicy.MinInterval,
                    RetryPolicy.MaxInterval,
                    RetryPolicy.IntervalDelta)
                .CreatePolicyContext(new Attempt());

            bool more = policy.CanRetry(failure, out RetryContext<Attempt> retry);
            for (int step = 0; step < theirs.Length; step++)
            {
                more.ShouldBeTrue();
                theirs[step] += retry.Delay!.Value.TotalSeconds / samples;
                more = retry.CanRetry(failure, out retry);
            }

            more.ShouldBeFalse();
        }

        for (int step = 0; step < theirs.Length; step++)
        {
            double ours = RetryPolicy.Standard[step].TotalSeconds;
            theirs[step].ShouldBe(ours, tolerance: ours * 0.15);
        }
    }

    private sealed class Attempt : BasePipeContext;

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_missing_or_blank_connection_string_fails_at_registration_naming_the_key(string? value)
    {
        // Eager, like AddSqlServer (§13.5), so a missing key fails before bus start; blank rows because an empty
        // environment variable configures an empty string.
        ServiceCollection services = new();

        InvalidOperationException exception = Should.Throw<InvalidOperationException>(() =>
            services.AddWolverineMessaging(Configuration(rabbitConnectionString: value)));

        exception.Message.ShouldContain("ConnectionStrings:RabbitMq");
    }
}
