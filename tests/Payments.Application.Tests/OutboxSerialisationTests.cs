using Payments.Application;
using System.Text.Json;
using Common.Infrastructure.Outbox;
using Common.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Payments.Domain.Intents.Events;
using Payments.Domain.Orders;
using Payments.Domain.Refunds;
using Payments.Domain.Refunds.Events;
using Payments.Infrastructure;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

/// <summary>The <c>Local</c> lane's payload contract (§9.4), over <see cref="MessageTypeMap"/>'s set.</summary>
/// <remarks>From the real registration: a hand-built <see cref="OutboxJson"/> misses a lost converter.</remarks>
public class OutboxSerialisationTests
{
    private static readonly DateTimeOffset Raised = new(2026, 9, 18, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Every_stageable_domain_event_round_trips_through_the_outbox_options()
    {
        // The map's set, not every IDomainEvent: a type it does not know cannot reach a payload column.
        using ServiceProvider provider = Registered();
        JsonSerializerOptions options = provider.GetRequiredService<OutboxJson>().Options;

        foreach (Type type in provider.GetRequiredService<MessageTypeMap>().StageableDomainEvents)
        {
            object sample = DomainEventSamples.Create(type);
            string json = JsonSerializer.Serialize(sample, type, options);
            object? read = JsonSerializer.Deserialize(json, type, options);

            // Re-serialising catches a member dropped on read; one dropped on write is in both strings, so the
            // read object is also held to the sample member by member.
            JsonSerializer
                .Serialize(read, type, options)
                .ShouldBe(json, $"{type.Name} cannot survive the Local lane");
            MemberWalk.Of(read).ShouldBe(MemberWalk.Of(sample), $"{type.Name} lost a member on the Local lane");
        }
    }

    [Fact]
    public void All_nine_domain_events_are_stageable()
    {
        // Named rather than counted, so an empty map fails and an added event is a decision.
        using ServiceProvider provider = Registered();

        provider.GetRequiredService<MessageTypeMap>().StageableDomainEvents.ShouldBe(
            [
                typeof(PaymentAuthorisedDomainEvent),
                typeof(PaymentDeclinedDomainEvent),
                typeof(PaymentRefundedDomainEvent),
                typeof(PaymentRefundFailedDomainEvent),
                typeof(PaymentReportedAfterCancellationDomainEvent),
                typeof(PaymentActionRequiredDomainEvent),
                typeof(PaymentCapturedDomainEvent),
                typeof(PaymentCaptureFailedDomainEvent),
                typeof(PaymentAttemptEndedDomainEvent)
            ],
            ignoreOrder: true);
    }

    private static ServiceProvider Registered()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Payments"] = "Server=none;Database=Payments;",
                ["ConnectionStrings:RabbitMq"] = "amqp://none"
            })
            .Build();

        ServiceCollection services = new();
        services.AddPaymentsInfrastructure(configuration, PaymentsHost.Api);
        return services.BuildServiceProvider();
    }

    /// <summary>The obstacle <c>ContractSamples</c> is in §12.6: an event with no sample fails, not skips.</summary>
    private static class DomainEventSamples
    {
        private static readonly OrderId Order = OrderId.New();

        private static readonly Dictionary<Type, object> Samples = new()
        {
            [typeof(PaymentAuthorisedDomainEvent)] =
                new PaymentAuthorisedDomainEvent(Order, "psp_1", 42.10m, "EUR", Raised),
            [typeof(PaymentDeclinedDomainEvent)] =
                new PaymentDeclinedDomainEvent(Order, "card_declined", Raised),
            [typeof(PaymentActionRequiredDomainEvent)] =
                new PaymentActionRequiredDomainEvent(Order, "redirect", Raised.AddMinutes(15), Raised),
            [typeof(PaymentReportedAfterCancellationDomainEvent)] =
                new PaymentReportedAfterCancellationDomainEvent(Order, "psp_1", Raised),
            [typeof(PaymentCapturedDomainEvent)] =
                new PaymentCapturedDomainEvent(Order, "default", "psp_1", 40m, "EUR", Raised),
            [typeof(PaymentCaptureFailedDomainEvent)] =
                new PaymentCaptureFailedDomainEvent(Order, "capture_expired", Raised),
            [typeof(PaymentAttemptEndedDomainEvent)] = new PaymentAttemptEndedDomainEvent(Order, 2, Raised),
            [typeof(PaymentRefundedDomainEvent)] =
                new PaymentRefundedDomainEvent(
                    Order,
                    RefundId.New(),
                    "default",
                    "psp_1",
                    42.10m,
                    "EUR",
                    Raised,
                    [new RefundLine(Guid.CreateVersion7(), 1.5m, 40m)]),
            [typeof(PaymentRefundFailedDomainEvent)] =
                new PaymentRefundFailedDomainEvent(Order, RefundId.New(), "refund_window_closed", Raised)
        };

        public static object Create(Type type) =>
            Samples.TryGetValue(type, out object? sample) ? sample
                : throw new InvalidOperationException(
                    $"{type.Name} is stageable on the Local lane but has no sample here. Add one — " +
                    "the round-trip assertion is what stops a member rename from deserialising to " +
                    "its default in production (§9.4).");
    }
}
