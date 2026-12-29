using Common.Application;
using Common.Contracts;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Ordering.V2;
using Common.Domain;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Application;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;
using Ordering.Domain.RegularPurchases.Events;
using Shouldly;
using System.Text.Json;
using Xunit;

namespace Ordering.Application.Tests;

/// <summary>§9.3's allow-list for Ordering, resolved through <c>AddOrderingApplication</c>, not constructed.</summary>
public class OrderingIntegrationEventMapperTests
{
    private static readonly DateTimeOffset Raised = new(2026, 8, 19, 9, 0, 0, TimeSpan.Zero);

    private static readonly OrderId Order = OrderId.New();

    private static readonly CustomerId Customer = new(Guid.CreateVersion7());

    private static readonly ProductId Product = ProductId.New();

    private static readonly OrderLineId Line = OrderLineId.New();

    private static IIntegrationEventMapper Mapper()
    {
        ServiceCollection services = new();
        services.AddOrderingApplication();

        return services
            .BuildServiceProvider()
            .CreateScope()
            .ServiceProvider
            .GetRequiredService<IIntegrationEventMapper>();
    }

    private static IReadOnlyList<OrderLineSnapshot> Lines() =>
        [new OrderLineSnapshot(Line, Product, 2.5m, Money.Of(64.99m, "EUR"))];

    [Fact]
    public void A_placed_order_becomes_its_version_2_contract()
    {
        IReadOnlyList<object> mapped = Mapper().Map(
            [
                new OrderPlacedDomainEvent(
                    Order,
                    Customer,
                    Money.Of(129.98m, "EUR"),
                    Lines(),
                    [],
                    Raised,
                    Money.Of(142.98m, "EUR"),
                    PriceHeldUntil: Raised.AddMinutes(15),
                    PriceLimit: Raised.AddMinutes(60),
                    PaymentChannel: "cash")
            ]);

        // Version 2 alone, as no message is published in both (ADR-282).
        OrderPlaced placed = mapped.ShouldHaveSingleItem().ShouldBeOfType<OrderPlaced>();

        placed.OrderId.ShouldBe(Order.Value);
        placed.CustomerId.ShouldBe(Customer.Value);
        placed.TotalAmount.ShouldBe(129.98m);
        placed.AuthorisationAmount.ShouldBe(142.98m, "each line at its upper bound (ADR-315)");
        placed.Currency.ShouldBe("EUR");
        placed.OccurredAt.ShouldBe(Raised);
        placed.PriceHeldUntil.ShouldBe(Raised.AddMinutes(15));
        placed.PriceLimit.ShouldBe(Raised.AddMinutes(60));
        placed.PaymentChannel.ShouldBe("cash");

        // The order, not a request id, because §9.6's saga correlates its instance on the same value.
        placed.CorrelationId.ShouldBe(Order.Value);
        placed.MessageId.ShouldNotBe(Guid.Empty);

        // The lines are what ReserveStock is drawn from (§9.6).
        PlacedLine line = placed.Lines.ShouldHaveSingleItem();
        line.LineId.ShouldBe(Line.Value);
        line.ProductId.ShouldBe(Product.Value);
        line.Unit.ShouldBe(UnitsOfMeasure.Piece);
        line.Quantity.ShouldBe(2.5m);
        line.UnitPrice.ShouldBe(64.99m);
    }

    [Fact]
    public void Every_order_contract_carries_how_its_total_is_made_up_and_what_each_line_bears()
    {
        OrderBreakdown breakdown = new(
            Money.Of(10m, "EUR"),
            Money.Of(2m, "EUR"),
            PricesIncludeTax: false,
            Money.Of(1.5m, "EUR"),
            Money.Of(3m, "EUR"));
        LineTax tax = new("standard", 0.2m, Money.Of(2m, "EUR"));
        IReadOnlyList<OrderChargeSnapshot> charges =
        [
            new OrderChargeSnapshot(
                "delivery",
                Money.Of(3m, "EUR"),
                Money.Of(0.5m, "EUR"),
                new LineTax("reduced", 0.05m, Money.Of(0.13m, "EUR")))
        ];
        IReadOnlyList<OrderLineSnapshot> lines =
        [
            new OrderLineSnapshot(
                Line,
                Product,
                1m,
                Money.Of(10m, "EUR"),
                ProductName: "Lamp",
                Tax: tax,
                Discount: Money.Of(1m, "EUR"))
        ];
        Address address = Address.Of("1 Test Street", null, "Almaty", "050000", "KZ");

        IReadOnlyList<object> mapped = Mapper().Map(
        [
            new OrderPlacedDomainEvent(
                Order,
                Customer,
                breakdown.Total(),
                lines,
                [],
                Raised,
                breakdown.Total(),
                breakdown,
                charges),
            new OrderConfirmedDomainEvent(
                Order,
                Customer,
                PaymentReference.Of("pay_1"),
                address,
                breakdown.Total(),
                lines,
                [],
                Raised,
                breakdown,
                charges),
            new OrderPackedDomainEvent(Order, breakdown.Total(), lines, [], Raised, 0, breakdown, charges),
            new OrderAmendedDomainEvent(Order, 1, breakdown.Total(), lines, Raised, breakdown, charges),
            new OrderAmendmentProposedDomainEvent(
                Order,
                new ProposalId(Guid.CreateVersion7()),
                breakdown.Total(),
                breakdown.Total(),
                [
                    new ProposedLineSnapshot(
                        Line,
                        Product,
                        UnitsOfMeasure.Piece,
                        1m,
                        1m,
                        Money.Of(10m, "EUR"),
                        null,
                        "Lamp",
                        tax,
                        Money.Of(1m, "EUR"))
                ],
                Raised,
                Raised,
                breakdown,
                charges)
        ]);

        // Read off the JSON, since the five contracts share no type and each owns its own line's.
        foreach (object contract in mapped)
        {
            JsonElement json = JsonSerializer.SerializeToElement(contract, contract.GetType());
            string name = contract.GetType().Name;
            json.GetProperty("TotalAmount").GetDecimal().ShouldBe(13.5m, name);
            json.GetProperty("SubtotalAmount").GetDecimal().ShouldBe(10m, name);
            json.GetProperty("DiscountAmount").GetDecimal().ShouldBe(1.5m, name);
            json.GetProperty("ChargesAmount").GetDecimal().ShouldBe(3m, name);
            json.GetProperty("TaxAmount").GetDecimal().ShouldBe(2m, name);
            json.GetProperty("PricesIncludeTax").GetBoolean().ShouldBeFalse(name);

            JsonElement line = json.GetProperty("Lines")[0];
            line.GetProperty("ProductName").GetString().ShouldBe("Lamp", name);
            line.GetProperty("DiscountAmount").GetDecimal().ShouldBe(1m, name);
            line.GetProperty("TaxCategory").GetString().ShouldBe("standard", name);
            line.GetProperty("TaxRate").GetDecimal().ShouldBe(0.2m, name);
            line.GetProperty("TaxAmount").GetDecimal().ShouldBe(2m, name);

            JsonElement charge = json.GetProperty("Charges")[0];
            charge.GetProperty("Kind").GetString().ShouldBe("delivery", name);
            charge.GetProperty("Amount").GetDecimal().ShouldBe(3m, name);
            charge.GetProperty("DiscountAmount").GetDecimal().ShouldBe(0.5m, name);
            charge.GetProperty("TaxCategory").GetString().ShouldBe("reduced", name);
            charge.GetProperty("TaxRate").GetDecimal().ShouldBe(0.05m, name);
            charge.GetProperty("TaxAmount").GetDecimal().ShouldBe(0.13m, name);
        }

        mapped.Count.ShouldBe(5);
    }

    [Fact]
    public void The_placed_the_amended_and_the_packed_line_each_say_where_the_line_is_filled_from()
    {
        LocationId location = new(Guid.CreateVersion7());
        IReadOnlyList<OrderLineSnapshot> lines =
            [new OrderLineSnapshot(Line, Product, 1m, Money.Of(10m, "EUR"), Location: location)];
        Money total = Money.Of(10m, "EUR");

        IReadOnlyList<object> mapped = Mapper().Map(
        [
            new OrderPlacedDomainEvent(Order, Customer, total, lines, [], Raised),
            new OrderAmendedDomainEvent(Order, 1, total, lines, Raised),
            new OrderPackedDomainEvent(Order, total, lines, [], Raised)
        ]);

        mapped.OfType<OrderPlaced>().Single().Lines.Single().LocationId.ShouldBe(location.Value);
        mapped.OfType<OrderAmended>().Single().Lines.Single().LocationId.ShouldBe(location.Value);
        mapped.OfType<OrderPacked>().Single().Lines.Single().LocationId.ShouldBe(location.Value);
    }

    [Fact]
    public void The_packed_line_says_which_batches_it_came_from_and_an_older_outbox_row_says_nothing()
    {
        OrderLineSnapshot older = new(Line, Product, 2m, Money.Of(10m, "EUR"));
        Money total = Money.Of(40m, "EUR");

        IReadOnlyList<PackedLine> lines = Mapper()
            .Map(
            [
                new OrderPackedDomainEvent(
                    Order,
                    total,
                    [older with { Batches = [new("A", 0.5m), new("B", 1.5m)] }, older],
                    [],
                    Raised)
            ])
            .OfType<OrderPacked>().Single().Lines;

        lines[0].Batches.ShouldBe([new("A", 0.5m), new("B", 1.5m)]);
        lines[1].Batches.ShouldBeNull();
    }

    [Fact]
    public void A_placed_order_from_an_outbox_row_older_than_the_bound_authorises_its_total()
    {
        IReadOnlyList<object> mapped = Mapper().Map(
            [new OrderPlacedDomainEvent(Order, Customer, Money.Of(129.98m, "EUR"), Lines(), [], Raised)]);

        // Every bound was its quantity when that row was written (ADR-311), so the total is what was bound.
        OrderPlaced placed = mapped.ShouldHaveSingleItem().ShouldBeOfType<OrderPlaced>();
        placed.AuthorisationAmount.ShouldBe(129.98m);
        placed.PriceHeldUntil.ShouldBeNull();
        placed.PriceLimit.ShouldBeNull();
    }

    [Fact]
    public void A_confirmed_order_carries_identifiers_and_no_address()
    {
        // Fully populated, since an empty address could not tell a mapper that drops it from one that never had it.
        Address address = Address.Of("12 Rue de la Paix", "Appartement 4", "Paris", "75002", "FR");

        IReadOnlyList<object> mapped = Mapper().Map(
            [
                new OrderConfirmedDomainEvent(
                    Order,
                    Customer,
                    PaymentReference.Of("psp-ref-1"),
                    address,
                    Money.Of(129.98m, "EUR"),
                    Lines(),
                    [],
                    Raised)
            ]);

        OrderConfirmed confirmed = mapped.ShouldHaveSingleItem().ShouldBeOfType<OrderConfirmed>();

        // The serialised payload, not the type, because the wire is what ADR-035 is about.
        string payload = JsonSerializer.Serialize(confirmed);

        // Bare substrings catch an address concatenated into one value; only the country is quoted, since a
        // bare FR matches inside the currency's EUR.
        foreach (string component in (string[])
            ["12 Rue de la Paix", "Appartement 4", "Paris", "75002"])
        {
            payload.ShouldNotContain(
                component,
                Case.Sensitive,
                $"§11.7: no part of the delivery address may reach the wire, and '{component}' did");
        }

        payload.ShouldNotContain(
            "\"FR\"",
            Case.Sensitive,
            "§11.7: no part of the delivery address may reach the wire, and the country did");

        ConfirmedLine line = confirmed.Lines.ShouldHaveSingleItem();
        line.LineId.ShouldBe(Line.Value);
        line.ProductId.ShouldBe(Product.Value);
        line.Quantity.ShouldBe(2.5m);
        line.UnitPrice.ShouldBe(64.99m);

        confirmed.CustomerId.ShouldBe(Customer.Value);
    }

    [Fact]
    public void A_packed_order_becomes_its_version_2_contract_with_the_lines_as_packed()
    {
        Guid[] requests = [Guid.CreateVersion7()];

        IReadOnlyList<object> mapped = Mapper().Map(
            [
                new OrderPackedDomainEvent(
                    Order,
                    Money.Of(162.48m, "EUR"),
                    Lines(),
                    requests,
                    Raised,
                    CustomerId: Customer)
            ]);

        OrderPacked packed = mapped.ShouldHaveSingleItem().ShouldBeOfType<OrderPacked>();

        packed.OrderId.ShouldBe(Order.Value);
        packed.CorrelationId.ShouldBe(Order.Value);
        packed.MessageId.ShouldNotBe(Guid.Empty);
        packed.OccurredAt.ShouldBe(Raised);
        packed.Revision.ShouldBe(0, "an event older than the member, or an order never amended (ADR-319)");
        packed.TotalAmount.ShouldBe(162.48m);
        packed.Currency.ShouldBe("EUR");
        packed.CustomerId.ShouldBe(Customer.Value, "Receipts shows a receipt to its own customer (ADR-366)");
        packed.ErasedUnder.ShouldBe(requests, "Shipping's shipment carries them as the confirmation's did (ADR-099)");

        PackedLine line = packed.Lines.ShouldHaveSingleItem();
        line.LineId.ShouldBe(Line.Value);
        line.ProductId.ShouldBe(Product.Value);
        line.Unit.ShouldBe(UnitsOfMeasure.Piece);
        line.OrderedQuantity.ShouldBe(2.5m);
        line.Quantity.ShouldBe(2.5m);
        line.UnitPrice.ShouldBe(64.99m);
    }

    [Fact]
    public void The_packed_order_says_which_supplements_paid_for_it_and_an_older_outbox_row_says_nothing()
    {
        OrderPackedDomainEvent older = new(Order, Money.Of(162.48m, "EUR"), Lines(), [], Raised);

        OrderPacked[] packed =
            [.. Mapper().Map([older with { SupplementSequences = [1, 3] }, older]).OfType<OrderPacked>()];

        packed[0].SupplementSequences.ShouldBe([1, 3]);
        packed[1].SupplementSequences.ShouldBeNull();
    }

    [Fact]
    public void An_amended_order_packs_at_its_last_revision_with_each_line_ordered_and_packed()
    {
        OrderLineSnapshot amended = new(Line, Product, 2.25m, Money.Of(64.99m, "EUR"), "KGM", 2.5m);

        IReadOnlyList<object> mapped = Mapper().Map(
            [new OrderPackedDomainEvent(Order, Money.Of(146.23m, "EUR"), [amended], [], Raised, 3)]);

        OrderPacked packed = mapped.ShouldHaveSingleItem().ShouldBeOfType<OrderPacked>();
        packed.Revision.ShouldBe(3);
        PackedLine line = packed.Lines.ShouldHaveSingleItem();
        line.OrderedQuantity.ShouldBe(2.5m);
        line.Quantity.ShouldBe(2.25m);
    }

    [Fact]
    public void An_amended_order_becomes_its_version_2_contract_with_every_line_and_the_new_total()
    {
        var replaced = OrderLineId.New();
        OrderLineSnapshot amended = new(Line, Product, 2.25m, Money.Of(64.99m, "EUR"), "KGM", 2.5m, replaced);

        IReadOnlyList<object> mapped = Mapper().Map(
            [new OrderAmendedDomainEvent(Order, 2, Money.Of(146.23m, "EUR"), [amended], Raised)]);

        OrderAmended contract = mapped.ShouldHaveSingleItem().ShouldBeOfType<OrderAmended>();

        contract.OrderId.ShouldBe(Order.Value);
        contract.CorrelationId.ShouldBe(Order.Value);
        contract.MessageId.ShouldNotBe(Guid.Empty);
        contract.OccurredAt.ShouldBe(Raised);
        contract.Revision.ShouldBe(2);
        contract.TotalAmount.ShouldBe(146.23m);
        contract.Currency.ShouldBe("EUR");

        AmendedLine line = contract.Lines.ShouldHaveSingleItem();
        line.LineId.ShouldBe(Line.Value);
        line.ProductId.ShouldBe(Product.Value);
        line.Unit.ShouldBe("KGM");
        line.OrderedQuantity.ShouldBe(2.5m);
        line.Quantity.ShouldBe(2.25m);
        line.UnitPrice.ShouldBe(64.99m);
        line.ReplacesLineId.ShouldBe(replaced.Value);
    }

    [Fact]
    public void A_proposal_becomes_its_contract_with_each_line_as_it_is_and_as_it_would_be()
    {
        ProposalId proposal = new(Guid.CreateVersion7());
        OrderLineId replaced = OrderLineId.New();
        ProposedLineSnapshot line = new(Line, Product, "KGM", 2.5m, 2.25m, Money.Of(64.99m, "EUR"), replaced);

        OrderAmendmentProposed contract = Mapper()
            .Map(
            [
                new OrderAmendmentProposedDomainEvent(
                    Order,
                    proposal,
                    Money.Of(146.23m, "EUR"),
                    Money.Of(150m, "EUR"),
                    [line],
                    Raised.AddMinutes(5),
                    Raised)
            ])
            .ShouldHaveSingleItem()
            .ShouldBeOfType<OrderAmendmentProposed>();

        contract.OrderId.ShouldBe(Order.Value);
        contract.CorrelationId.ShouldBe(Order.Value);
        contract.MessageId.ShouldNotBe(Guid.Empty);
        contract.OccurredAt.ShouldBe(Raised);
        contract.ProposalId.ShouldBe(proposal.Value);
        contract.TotalAmount.ShouldBe(146.23m);
        contract.HeldAmount.ShouldBe(150m);
        contract.Currency.ShouldBe("EUR");
        contract.ExpiresAt.ShouldBe(Raised.AddMinutes(5));

        var mapped = contract.Lines.ShouldHaveSingleItem();
        mapped.LineId.ShouldBe(Line.Value);
        mapped.ProductId.ShouldBe(Product.Value);
        mapped.Unit.ShouldBe("KGM");
        mapped.CurrentQuantity.ShouldBe(2.5m);
        mapped.Quantity.ShouldBe(2.25m);
        mapped.UnitPrice.ShouldBe(64.99m);
        mapped.ReplacesLineId.ShouldBe(replaced.Value);
    }

    [Fact]
    public void A_reminder_becomes_its_contract_under_its_own_id_and_names_no_product()
    {
        Guid reminder = Guid.CreateVersion7();
        Guid request = Guid.CreateVersion7();

        RegularPurchasesRunningOut contract = Mapper()
            .Map([new RegularPurchasesRunningOutDomainEvent(reminder, Customer, [request], Raised)])
            .ShouldHaveSingleItem()
            .ShouldBeOfType<RegularPurchasesRunningOut>();

        contract.ReminderId.ShouldBe(reminder);
        contract.CorrelationId.ShouldBe(reminder);
        contract.MessageId.ShouldNotBe(Guid.Empty);
        contract.OccurredAt.ShouldBe(Raised);
        contract.CustomerId.ShouldBe(Customer.Value);
        contract.ErasedUnder.ShouldBe([request]);
    }

    [Fact]
    public void An_acceptance_becomes_its_contract()
    {
        ProposalId proposal = new(Guid.CreateVersion7());

        OrderAmendmentAccepted contract = Mapper()
            .Map([new OrderAmendmentAcceptedDomainEvent(Order, proposal, Money.Of(146.23m, "EUR"), Raised)])
            .ShouldHaveSingleItem()
            .ShouldBeOfType<OrderAmendmentAccepted>();

        contract.OrderId.ShouldBe(Order.Value);
        contract.CorrelationId.ShouldBe(Order.Value);
        contract.MessageId.ShouldNotBe(Guid.Empty);
        contract.OccurredAt.ShouldBe(Raised);
        contract.ProposalId.ShouldBe(proposal.Value);
        contract.TotalAmount.ShouldBe(146.23m);
        contract.Currency.ShouldBe("EUR");
        (contract.SupplementAmount, contract.SupplementSequence, contract.SupplementExpiresAt)
            .ShouldBe((null, null, null), "Payments reads one that is there as money to ask for");
    }

    [Fact]
    public void A_supplement_travels_on_the_acceptance_the_amendment_and_the_end()
    {
        ProposalId proposal = new(Guid.CreateVersion7());
        Money total = Money.Of(146.23m, "EUR");

        IReadOnlyList<object> mapped = Mapper().Map(
        [
            new OrderAmendmentAcceptedDomainEvent(
                Order,
                proposal,
                total,
                Raised,
                new Supplement(2, Money.Of(6.25m, "EUR"), Raised.AddMinutes(5))),
            new OrderAmendedDomainEvent(Order, 1, total, Lines(), Raised, SupplementSequence: 2),
            new OrderAmendmentClosedDomainEvent(Order, proposal, ProposalState.Unpaid, Raised, 3)
        ]);

        OrderAmendmentAccepted accepted = mapped[0].ShouldBeOfType<OrderAmendmentAccepted>();
        (accepted.SupplementAmount, accepted.SupplementSequence, accepted.SupplementExpiresAt)
            .ShouldBe((6.25m, 2, Raised.AddMinutes(5)));
        mapped[1].ShouldBeOfType<OrderAmended>().SupplementSequence.ShouldBe(2);
        mapped[2].ShouldBeOfType<OrderAmendmentClosed>().SupplementSequence.ShouldBe(3);
    }

    [Theory]
    [InlineData(ProposalState.Declined, "declined")]
    [InlineData(ProposalState.Expired, "expired")]
    [InlineData(ProposalState.Withdrawn, "withdrawn")]
    [InlineData(ProposalState.Cancelled, "cancelled")]
    [InlineData(ProposalState.Unpaid, "unpaid")]
    public void Every_other_ending_becomes_one_contract_with_its_wire_code(ProposalState outcome, string code)
    {
        ProposalId proposal = new(Guid.CreateVersion7());

        OrderAmendmentClosed contract = Mapper()
            .Map([new OrderAmendmentClosedDomainEvent(Order, proposal, outcome, Raised)])
            .ShouldHaveSingleItem()
            .ShouldBeOfType<OrderAmendmentClosed>();

        contract.OrderId.ShouldBe(Order.Value);
        contract.CorrelationId.ShouldBe(Order.Value);
        contract.MessageId.ShouldNotBe(Guid.Empty);
        contract.OccurredAt.ShouldBe(Raised);
        contract.ProposalId.ShouldBe(proposal.Value);
        contract.Outcome.ShouldBe(code);
    }

    [Fact]
    public void A_hold_that_ends_becomes_the_contract_of_what_was_found()
    {
        IReadOnlyList<object> mapped = Mapper().Map(
        [
            new OrderPriceHoldExtendedDomainEvent(Order, 1, Raised.AddMinutes(15), Raised),
            new OrderPricesMovedDomainEvent(Order, 2, Raised)
        ]);

        OrderPriceHoldExtended extended = mapped[0].ShouldBeOfType<OrderPriceHoldExtended>();
        (extended.OrderId, extended.CorrelationId, extended.OccurredAt).ShouldBe((Order.Value, Order.Value, Raised));
        (extended.Attempt, extended.PriceHeldUntil).ShouldBe((1, Raised.AddMinutes(15)));
        OrderPricesMoved moved = mapped[1].ShouldBeOfType<OrderPricesMoved>();
        (moved.OrderId, moved.CorrelationId, moved.OccurredAt).ShouldBe((Order.Value, Order.Value, Raised));
        moved.Attempt.ShouldBe(2);
        moved.MessageId.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public void A_proposed_price_becomes_a_contract_with_both_prices_and_both_pairs_of_amounts()
    {
        ProposalId proposal = new(Guid.CreateVersion7());

        OrderPriceProposed contract = Mapper()
            .Map(
            [
                new OrderPriceProposedDomainEvent(
                    Order,
                    proposal,
                    2,
                    Money.Of(100m, "EUR"),
                    Money.Of(120m, "EUR"),
                    Money.Of(110m, "EUR"),
                    Money.Of(132m, "EUR"),
                    [new(Line, Product, Money.Of(50m, "EUR"), Money.Of(60m, "EUR"))],
                    Raised.AddMinutes(10),
                    Raised)
            ])
            .ShouldHaveSingleItem()
            .ShouldBeOfType<OrderPriceProposed>();

        (contract.OrderId, contract.CorrelationId, contract.OccurredAt).ShouldBe((Order.Value, Order.Value, Raised));
        (contract.ProposalId, contract.Attempt, contract.Currency).ShouldBe((proposal.Value, 2, "EUR"));
        (contract.HeldTotalAmount, contract.TotalAmount).ShouldBe((100m, 120m));
        (contract.HeldAuthorisationAmount, contract.AuthorisationAmount).ShouldBe((110m, 132m));
        contract.ExpiresAt.ShouldBe(Raised.AddMinutes(10));
        contract.Lines.ShouldHaveSingleItem().ShouldBe(new ProposedPrice(Line.Value, Product.Value, 50m, 60m));
    }

    [Theory]
    [InlineData(ProposalState.Accepted, PriceProposalOutcomes.Accepted)]
    [InlineData(ProposalState.Declined, PriceProposalOutcomes.Declined)]
    [InlineData(ProposalState.Expired, PriceProposalOutcomes.Unanswered)]
    [InlineData(ProposalState.Cancelled, PriceProposalOutcomes.Cancelled)]
    public void Every_ending_of_a_proposed_price_has_its_own_wire_code(ProposalState outcome, string code)
    {
        ProposalId proposal = new(Guid.CreateVersion7());

        OrderPriceProposalClosed contract = Mapper()
            .Map([new OrderPriceProposalClosedDomainEvent(Order, proposal, outcome, Raised)])
            .ShouldHaveSingleItem()
            .ShouldBeOfType<OrderPriceProposalClosed>();

        (contract.OrderId, contract.CorrelationId, contract.OccurredAt).ShouldBe((Order.Value, Order.Value, Raised));
        (contract.ProposalId, contract.Outcome).ShouldBe((proposal.Value, code));
    }

    [Fact]
    public void An_order_priced_again_becomes_a_contract_with_every_new_amount()
    {
        ProposalId proposal = new(Guid.CreateVersion7());
        OrderRepricedDomainEvent repriced = new(
            Order,
            2,
            Money.Of(123m, "EUR"),
            Money.Of(135m, "EUR"),
            new OrderBreakdown(
                Money.Of(120m, "EUR"),
                Money.Of(20m, "EUR"),
                true,
                Money.Of(2m, "EUR"),
                Money.Of(5m, "EUR")),
            [
                new OrderLineSnapshot(
                    Line,
                    Product,
                    2m,
                    Money.Of(60m, "EUR"),
                    Tax: new LineTax("standard", 20m, Money.Of(19m, "EUR")),
                    Discount: Money.Of(2m, "EUR"))
            ],
            Raised.AddMinutes(15),
            Money.Of(103m, "EUR"),
            proposal,
            Raised);

        IReadOnlyList<object> mapped = Mapper().Map([repriced, repriced with { ProposalId = null }]);

        OrderRepriced contract = mapped[0].ShouldBeOfType<OrderRepriced>();
        (contract.OrderId, contract.CorrelationId, contract.OccurredAt).ShouldBe((Order.Value, Order.Value, Raised));
        (contract.Attempt, contract.TotalAmount, contract.AuthorisationAmount).ShouldBe((2, 123m, 135m));
        (contract.SubtotalAmount, contract.DiscountAmount, contract.ChargesAmount, contract.TaxAmount)
            .ShouldBe((120m, 2m, 5m, 20m));
        (contract.Currency, contract.PriceHeldUntil).ShouldBe(("EUR", Raised.AddMinutes(15)));
        (contract.PreviousTotalAmount, contract.ProposalId).ShouldBe((103m, proposal.Value));
        contract.Lines.ShouldHaveSingleItem().ShouldBe(new RepricedLine(Line.Value, Product.Value, 60m, 2m, 19m));
        mapped[1].ShouldBeOfType<OrderRepriced>().ProposalId.ShouldBeNull("nobody was asked");
    }

    [Fact]
    public void Each_of_the_three_events_carries_the_requests_the_order_was_placed_under()
    {
        Guid[] requests = [Guid.CreateVersion7(), Guid.CreateVersion7()];

        IReadOnlyList<object> mapped = Mapper().Map(
        [
            new OrderPlacedDomainEvent(Order, Customer, Money.Of(129.98m, "EUR"), Lines(), requests, Raised),
            new OrderConfirmedDomainEvent(
                Order,
                Customer,
                PaymentReference.Of("psp-ref-1"),
                Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
                Money.Of(129.98m, "EUR"),
                Lines(),
                requests,
                Raised),
            new OrderCancelledDomainEvent(
                Order,
                Customer,
                CancellationReason.PaymentTimeout,
                CancellationOrigin.Workflow,
                requests,
                Raised)
        ]);

        mapped.OfType<OrderPlaced>().Single().ErasedUnder.ShouldBe(requests);
        mapped.OfType<OrderConfirmed>().Single().ErasedUnder.ShouldBe(requests);
        mapped.OfType<OrderCancelled>().Single().ErasedUnder.ShouldBe(requests);
    }

    [Fact]
    public void A_cancellation_carries_the_wire_code_and_not_the_enum_name()
    {
        // CancellationReason's member names are not the contract, so a rename cannot break a consumer.
        IReadOnlyList<object> mapped = Mapper().Map(
            [new OrderCancelledDomainEvent(
                Order,
                Customer,
                CancellationReason.PaymentTimeout,
                CancellationOrigin.Workflow,
                [],
                Raised)]);

        OrderCancelled cancelled = mapped.ShouldHaveSingleItem().ShouldBeOfType<OrderCancelled>();

        cancelled.Reason.ShouldBe(
            CancelReasons.PaymentTimeout,
            "the saga sends payment_timeout and the published fact has to say the same thing — §13.3 " +
            "tags orders.cancelled with it, and a decline and a silent PSP are a different incident");
        cancelled.Reason.ShouldNotBe(nameof(CancellationReason.PaymentTimeout));
    }

    [Theory]
    [InlineData(CancellationOrigin.User, CancelOrigins.User)]
    [InlineData(CancellationOrigin.Workflow, CancelOrigins.Workflow)]
    public void A_cancellation_carries_its_origin_onto_the_wire(
        CancellationOrigin origin,
        string expected)
    {
        // The saga reads this field alone to tell its own echo, and absent is a legal shape on the contract.
        IReadOnlyList<object> mapped = Mapper().Map(
            [
                new OrderCancelledDomainEvent(
                    Order,
                    Customer,
                    CancellationReason.CustomerRequest,
                    origin,
                    [],
                    Raised)
            ]);

        OrderCancelled cancelled = mapped.ShouldHaveSingleItem().ShouldBeOfType<OrderCancelled>();

        cancelled.Origin.ShouldBe(expected);
        cancelled.Origin.ShouldNotBe(nameof(CancellationOrigin.Workflow));
    }

    [Fact]
    public void The_local_events_reach_no_contract()
    {
        // §3.2's Publishes column; OrderShipped is Shipping's fact, and republishing it would give it two owners.
        IReadOnlyList<object> mapped = Mapper().Map(
            [
                new OrderStockConfirmedDomainEvent(Order, Money.Of(129.98m, "EUR"), Raised),
                new PackingClaimLapsedDomainEvent(Order, Raised.AddMinutes(-30), Raised),
                new OrderShippedDomainEvent(Order, Customer, TrackingNumber.Of("TRACK-1"), Raised)
            ]);

        mapped.ShouldBeEmpty("an unregistered domain event is local-only, and that is not an error");
    }

    [Fact]
    public void Every_mapped_event_mints_its_own_message_id()
    {
        // The id is the outbox key, the header and the inbox key at once (§9.1), so a shared one drops the second.
        IReadOnlyList<object> mapped = Mapper().Map(
            [
                new OrderPlacedDomainEvent(Order, Customer, Money.Of(129.98m, "EUR"), Lines(), [], Raised),
                new OrderCancelledDomainEvent(
                    Order,
                    Customer,
                    CancellationReason.OutOfStock,
                    CancellationOrigin.Workflow,
                    [],
                    Raised)
            ]);

        mapped.Count.ShouldBe(2);

        Guid[] ids = [.. mapped.Cast<IIntegrationEvent>().Select(e => e.MessageId)];

        ids.ShouldBeUnique();
        ids.ShouldAllBe(id => id != Guid.Empty);
    }
}
