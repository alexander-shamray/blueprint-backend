using System.Text.Json;
using Common.Infrastructure.Outbox;
using Common.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;
using Ordering.Domain.RegularPurchases.Events;
using Ordering.Infrastructure;
using Shouldly;
using Xunit;

namespace Ordering.Application.Tests;

/// <summary>The <c>Local</c> lane's payload contract (§9.4), over the registered options as §12.4 argues.</summary>
public class OutboxSerialisationTests
{
    private static readonly DateTimeOffset Raised = new(2026, 8, 16, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Every_stageable_domain_event_round_trips_through_the_outbox_options()
    {
        // Not "every IDomainEvent": the map is the set the outbox can actually carry.
        using ServiceProvider provider = Registered();
        JsonSerializerOptions options = provider.GetRequiredService<OutboxJson>().Options;

        foreach (Type type in provider.GetRequiredService<MessageTypeMap>().StageableDomainEvents)
        {
            object sample = DomainEventSamples.Create(type);
            string json = JsonSerializer.Serialize(sample, type, options);
            object? read = JsonSerializer.Deserialize(json, type, options);

            // Through the payload, because a record compares its list members by reference.
            JsonSerializer
                .Serialize(read, type, options)
                .ShouldBe(json, $"{type.Name} cannot survive the Local lane");

            // And against the sample, member by member: a loss on write is in both strings above, and the
            // sample is what a converter that rounds or omits a member must be held to.
            MemberWalk.Of(read).ShouldBe(MemberWalk.Of(sample), $"{type.Name} lost a member on the Local lane");
        }
    }

    [Fact]
    public void Every_domain_event_is_stageable()
    {
        // The loop above is vacuous on an empty map, and naming each makes an added event fail until named here.
        using ServiceProvider provider = Registered();

        provider.GetRequiredService<MessageTypeMap>().StageableDomainEvents.ShouldBe(
            [
                typeof(OrderPlacedDomainEvent),
                typeof(OrderStockConfirmedDomainEvent),
                typeof(OrderConfirmedDomainEvent),
                typeof(OrderPackedDomainEvent),
                typeof(OrderAmendedDomainEvent),
                typeof(OrderAmendmentProposedDomainEvent),
                typeof(OrderAmendmentAcceptedDomainEvent),
                typeof(OrderAmendmentClosedDomainEvent),
                typeof(OrderPriceHoldExtendedDomainEvent),
                typeof(OrderPricesMovedDomainEvent),
                typeof(OrderPriceProposedDomainEvent),
                typeof(OrderPriceProposalClosedDomainEvent),
                typeof(OrderRepricedDomainEvent),
                typeof(PackingClaimLapsedDomainEvent),
                typeof(OrderShippedDomainEvent),
                typeof(OrderCancelledDomainEvent),
                typeof(RegularPurchasesRunningOutDomainEvent)
            ],
            ignoreOrder: true);
    }

    [Theory]
    [InlineData("""{"Amount":19.99,"Currency":"EUR","Note":{"Amount":1,"Currency":"USD"}}""")]
    [InlineData("""{"Note":{"Amount":1,"Currency":"USD"},"Amount":19.99,"Currency":"EUR"}""")]
    [InlineData("""{"Amount":19.99,"Note":[{"Amount":1}],"Currency":"EUR"}""")]
    public void A_money_payload_ignores_members_a_later_version_added(string json)
    {
        // §9.2 makes an added member backward-compatible, so the converter must skip the whole unknown value.
        using ServiceProvider provider = Registered();

        JsonSerializer
            .Deserialize<Money>(json, provider.GetRequiredService<OutboxJson>().Options)
            .ShouldBe(Money.Of(19.99m, "EUR"));
    }

    [Fact]
    public void An_address_payload_keeps_an_absent_second_line_absent()
    {
        using ServiceProvider provider = Registered();
        JsonSerializerOptions options = provider.GetRequiredService<OutboxJson>().Options;

        Address address = Address.Of("1 Test Street", null, "Almaty", "050000", "KZ");

        JsonSerializer
            .Deserialize<Address>(JsonSerializer.Serialize(address, options), options)
            .ShouldBe(address);
    }

    [Fact]
    public void An_address_payload_written_before_the_details_reads_back_with_none()
    {
        // A row staged by the version before this one confirms after the rollout, and described no details (ADR-286).
        using ServiceProvider provider = Registered();
        JsonSerializerOptions options = provider.GetRequiredService<OutboxJson>().Options;

        JsonSerializer
            .Deserialize<Address>(
                """{"Line1":"1 Test Street","Line2":null,"City":"Almaty","PostalCode":"050000","Country":"KZ"}""",
                options)
            .ShouldBe(Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"));
    }

    [Fact]
    public void An_address_payload_with_half_a_pair_of_coordinates_is_refused()
    {
        using ServiceProvider provider = Registered();
        JsonSerializerOptions options = provider.GetRequiredService<OutboxJson>().Options;

        Should.Throw<Common.Domain.DomainException>(() => JsonSerializer.Deserialize<Address>(
            """
            {"Line1":"1 Test Street","Line2":null,"City":"Almaty","PostalCode":"050000","Country":"KZ",
             "Details":{"Latitude":43.25,"Longitude":null}}
            """,
            options));
    }

    [Fact]
    public void An_erased_address_payload_reads_back_as_the_erased_address()
    {
        // An order erased mid-saga confirms with the blank its erasure wrote, and Address.Of refuses that shape.
        using ServiceProvider provider = Registered();
        JsonSerializerOptions options = provider.GetRequiredService<OutboxJson>().Options;

        JsonSerializer
            .Deserialize<Address>(
                """{"Line1":"","Line2":null,"City":"","PostalCode":"","Country":"ZZ"}""",
                options)
            .ShouldBe(Address.Erased);
    }

    [Fact]
    public void A_blank_address_that_is_not_the_erased_one_is_still_refused()
    {
        using ServiceProvider provider = Registered();
        JsonSerializerOptions options = provider.GetRequiredService<OutboxJson>().Options;

        Should.Throw<Common.Domain.DomainException>(() => JsonSerializer.Deserialize<Address>(
            """{"Line1":"","Line2":null,"City":"","PostalCode":"","Country":"KZ"}""",
            options));
    }

    private static ServiceProvider Registered()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Ordering"] = "Server=none;Database=Ordering;",
                ["ConnectionStrings:RabbitMq"] = "amqp://none",
                // AddRedisConnections reads both eagerly; nothing here resolves a multiplexer.
                ["ConnectionStrings:RedisCache"] = "redis.invalid:6379",
                ["ConnectionStrings:RedisCoordination"] = "redis.invalid:6380"
            })
            .Build();

        ServiceCollection services = new();
        services.AddOrderingInfrastructure(configuration);
        return services.BuildServiceProvider();
    }

    /// <summary>§12.4's deliberate obstacle: a new domain event with no sample fails, not skipped.</summary>
    private static class DomainEventSamples
    {
        private static readonly OrderId Order = OrderId.New();
        private static readonly CustomerId Customer = new(Guid.CreateVersion7());
        private static readonly Money Total = Money.Of(19.99m, "EUR");

        private static readonly LineTax Tax = new("standard", 0.2m, Money.Of(4.50m, "EUR"));

        private static readonly IReadOnlyList<OrderLineSnapshot> Lines =
            [new OrderLineSnapshot(OrderLineId.New(), ProductId.New(), 2.5m, Money.Of(9.995m, "EUR"))];

        // Every member set, so a lost ordered quantity fails the round trip rather than reading as the quantity.
        private static readonly IReadOnlyList<OrderLineSnapshot> Amended =
        [
            new OrderLineSnapshot(
                OrderLineId.New(),
                ProductId.New(),
                2.25m,
                Money.Of(9.995m, "EUR"),
                "KGM",
                2.5m,
                OrderLineId.New(),
                "Apples",
                Tax,
                Money.Of(1.25m, "EUR"),
                new LocationId(Guid.CreateVersion7()),
                [new LineBatch("L2412-07", 1.25m)])
        ];

        private static readonly OrderBreakdown Breakdown =
            new(Total, Tax.Amount, PricesIncludeTax: false, Money.Of(2.25m, "EUR"), Money.Of(3m, "EUR"));

        private static readonly IReadOnlyList<OrderChargeSnapshot> Charges =
            [new OrderChargeSnapshot("delivery", Money.Of(3m, "EUR"), Money.Of(1m, "EUR"), Tax)];

        private static readonly Dictionary<Type, object> Samples = new()
        {
            [typeof(OrderPlacedDomainEvent)] =
                new OrderPlacedDomainEvent(
                    Order,
                    Customer,
                    Total,
                    Lines,
                    [],
                    Raised,
                    Total,
                    Breakdown,
                    Charges,
                    Raised.AddMinutes(15),
                    Raised.AddMinutes(60),
                    "cash"),
            [typeof(OrderStockConfirmedDomainEvent)] =
                new OrderStockConfirmedDomainEvent(Order, Total, Raised),
            [typeof(OrderConfirmedDomainEvent)] = new OrderConfirmedDomainEvent(
                Order,
                Customer,
                PaymentReference.Of("pay_123"),
                Address.Of(
                    "1 Test Street",
                    "Flat 4",
                    "Almaty",
                    "050000",
                    "KZ",
                    DeliveryDetails.Of("12", "B", "3", "1234#", "Ring twice", true, 43.238949m, -76.889701m)),
                Total,
                Lines,
                [],
                Raised,
                Breakdown,
                Charges,
                true),
            [typeof(OrderPackedDomainEvent)] =
                new OrderPackedDomainEvent(
                    Order,
                    Total,
                    Amended,
                    [Guid.CreateVersion7()],
                    Raised,
                    2,
                    Breakdown,
                    Charges,
                    Customer,
                    [1, 3]),
            [typeof(OrderAmendedDomainEvent)] =
                new OrderAmendedDomainEvent(
                    Order,
                    2,
                    Total,
                    Amended,
                    Raised,
                    Breakdown,
                    Charges,
                    2,
                    Money.Of(17.25m, "EUR")),
            [typeof(OrderAmendmentProposedDomainEvent)] = new OrderAmendmentProposedDomainEvent(
                Order,
                new ProposalId(Guid.CreateVersion7()),
                Total,
                Money.Of(21.50m, "EUR"),
                [
                    new ProposedLineSnapshot(
                        OrderLineId.New(),
                        ProductId.New(),
                        "KGM",
                        2.5m,
                        2.25m,
                        Money.Of(9.995m, "EUR"),
                        OrderLineId.New(),
                        "Apples",
                        Tax,
                        Money.Of(1.25m, "EUR"))
                ],
                Raised.AddMinutes(5),
                Raised,
                Breakdown,
                Charges),
            [typeof(OrderAmendmentAcceptedDomainEvent)] = new OrderAmendmentAcceptedDomainEvent(
                Order,
                new ProposalId(Guid.CreateVersion7()),
                Total,
                Raised,
                new Supplement(2, Money.Of(2.75m, "EUR"), Raised.AddMinutes(5)),
                Raised.AddMinutes(-2)),
            [typeof(OrderAmendmentClosedDomainEvent)] = new OrderAmendmentClosedDomainEvent(
                Order,
                new ProposalId(Guid.CreateVersion7()),
                ProposalState.Withdrawn,
                Raised,
                2),
            [typeof(OrderPriceHoldExtendedDomainEvent)] =
                new OrderPriceHoldExtendedDomainEvent(Order, 2, Raised.AddMinutes(15), Raised),
            [typeof(OrderPricesMovedDomainEvent)] = new OrderPricesMovedDomainEvent(Order, 2, Raised),
            [typeof(OrderPriceProposedDomainEvent)] = new OrderPriceProposedDomainEvent(
                Order,
                new ProposalId(Guid.CreateVersion7()),
                2,
                Money.Of(17.25m, "EUR"),
                Total,
                Money.Of(18.25m, "EUR"),
                Money.Of(21.50m, "EUR"),
                [
                    new ProposedPriceSnapshot(
                        OrderLineId.New(),
                        ProductId.New(),
                        Money.Of(9.995m, "EUR"),
                        Money.Of(10.995m, "EUR"))
                ],
                Raised.AddMinutes(10),
                Raised),
            [typeof(OrderPriceProposalClosedDomainEvent)] = new OrderPriceProposalClosedDomainEvent(
                Order,
                new ProposalId(Guid.CreateVersion7()),
                ProposalState.Declined,
                Raised,
                Raised.AddMinutes(-2)),
            [typeof(OrderRepricedDomainEvent)] = new OrderRepricedDomainEvent(
                Order,
                2,
                Total,
                Money.Of(21.50m, "EUR"),
                Breakdown,
                Lines,
                Raised.AddMinutes(15),
                Money.Of(17.25m, "EUR"),
                new ProposalId(Guid.CreateVersion7()),
                Raised),
            [typeof(PackingClaimLapsedDomainEvent)] =
                new PackingClaimLapsedDomainEvent(Order, Raised.AddMinutes(-30), Raised),
            [typeof(OrderShippedDomainEvent)] =
                new OrderShippedDomainEvent(Order, Customer, TrackingNumber.Of("TRK-1"), Raised),
            [typeof(OrderCancelledDomainEvent)] =
                new OrderCancelledDomainEvent(
                    Order,
                    Customer,
                    CancellationReason.CustomerRequest,
                    CancellationOrigin.User,
                    [],
                    Raised,
                    true),
            [typeof(RegularPurchasesRunningOutDomainEvent)] =
                new RegularPurchasesRunningOutDomainEvent(
                    Guid.CreateVersion7(),
                    Customer,
                    [Guid.CreateVersion7()],
                    Raised)
        };

        public static object Create(Type type) =>
            Samples.TryGetValue(type, out object? sample) ? sample
                : throw new InvalidOperationException(
                    $"{type.Name} is stageable on the Local lane but has no sample here. Add one — " +
                    "the round-trip assertion is what stops a member rename from deserialising to " +
                    "its default in production (§9.4).");
    }
}
