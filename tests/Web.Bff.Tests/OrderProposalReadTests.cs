// Removed with: Ordering
using System.Text.Json;
using Common.Application;
using Common.Contracts.Ordering.V2;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Web.Bff.Orders;
using Xunit;

namespace Web.Bff.Tests;

/// <summary>ADR-335's proposal from its events to the buyer's detail, over the real schema.</summary>
[Collection(nameof(BffIntegrationCollection))]
public sealed class OrderProposalReadTests(BffServiceFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset At = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);

    private readonly Guid _buyer = Guid.CreateVersion7();

    private readonly Guid _order = Guid.CreateVersion7();

    private readonly Guid _proposal = Guid.CreateVersion7();

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();
        await ApplyAsync(OrderEvents.Placed(_order, _buyer, At.AddHours(-1)));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task An_open_proposal_is_shown_as_the_lines_it_would_change_and_the_total_it_would_give()
    {
        var kept = Guid.CreateVersion7();
        var candle = Guid.CreateVersion7();
        var lampLine = Guid.CreateVersion7();
        await ApplyAsync(OrderEvents.Published(OrderEvents.Lamp, "Walnut desk lamp", At.AddDays(-2)));
        await ApplyAsync(OrderEvents.Renamed(
            candle,
            "Candle",
            At.AddDays(-2),
            new Dictionary<string, string> { ["de"] = "Kerze" }));

        await ApplyAsync(OrderEvents.Proposed(_order, _proposal, At) with
        {
            TotalAmount = 41.52m,
            Lines =
            [
                new ProposedLine(lampLine, OrderEvents.Lamp, "C62", 3, 1, 19.99m, null),
                new ProposedLine(Guid.CreateVersion7(), kept, "C62", 2, 2, 1m, null),
                new ProposedLine(Guid.CreateVersion7(), candle, "KGM", 0, 1.305m, 15m, lampLine)
            ]
        });

        OrderDetail detail = await ReadAsync("de-AT");
        ProposalFacts proposal = detail.Proposal.ShouldNotBeNull();
        proposal.ProposalId.ShouldBe(_proposal);
        proposal.Total.ShouldBe(new Money(41.52m, OrderEvents.Currency));
        proposal.ProposedAt.ShouldBe(At);
        proposal.ExpiresAt.ShouldBe(At.AddMinutes(5));
        proposal.Lines.ShouldBe(
        [
            new ProposalLine(
                OrderEvents.Lamp,
                "Walnut desk lamp",
                "C62",
                3,
                1,
                new Money(19.99m, OrderEvents.Currency),
                new Money(19.99m, OrderEvents.Currency),
                ReplacesProductId: null),
            new ProposalLine(
                candle,
                "Kerze",
                "KGM",
                0,
                1.305m,
                new Money(15m, OrderEvents.Currency),
                new Money(19.58m, OrderEvents.Currency),
                OrderEvents.Lamp)
        ]);
        detail.Total.ShouldBe(new Money(OrderEvents.Total, OrderEvents.Currency), "the order has not changed");
        detail.Lines.ShouldHaveSingleItem().Quantity.ShouldBe(3);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_proposal_that_ended_either_way_is_shown_no_more(bool accepted)
    {
        await ApplyAsync(OrderEvents.Proposed(_order, _proposal, At));
        DateTimeOffset open = (await fixture.OrderAsync(_order))!.AsOf;

        await EndAsync(accepted);

        (await ReadAsync()).Proposal.ShouldBeNull();
        (await fixture.OrderAsync(_order))!.AsOf.ShouldBeGreaterThan(open, "an open stream has to send the change");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_end_that_arrives_before_its_proposal_keeps_it_from_ever_being_shown(bool accepted)
    {
        DateTimeOffset before = (await fixture.OrderAsync(_order))!.AsOf;

        await EndAsync(accepted);
        await ApplyAsync(OrderEvents.Proposed(_order, _proposal, At));

        (await ReadAsync()).Proposal.ShouldBeNull();
        (await fixture.OrderAsync(_order))!.AsOf.ShouldBe(before, "ADR-261: no response ever showed either");
    }

    [Fact]
    public async Task A_second_copy_of_each_writes_nothing()
    {
        await ApplyAsync(OrderEvents.Proposed(_order, _proposal, At));
        DateTimeOffset proposed = (await fixture.OrderAsync(_order))!.AsOf;
        await ApplyAsync(OrderEvents.Proposed(_order, _proposal, At.AddHours(1)) with { TotalAmount = 1m });

        ProposalFacts held = (await ReadAsync()).Proposal.ShouldNotBeNull();
        (held.ProposedAt, held.Total.Amount).ShouldBe((At, 39.98m));
        (await fixture.OrderAsync(_order))!.AsOf.ShouldBe(proposed);

        await EndAsync(accepted: false);
        DateTimeOffset closed = (await fixture.OrderAsync(_order))!.AsOf;
        await EndAsync(accepted: false);
        (await fixture.OrderAsync(_order))!.AsOf.ShouldBe(closed);
    }

    [Fact]
    public async Task A_later_proposal_is_shown_whatever_became_of_the_first()
    {
        Guid second = Guid.CreateVersion7();
        await ApplyAsync(OrderEvents.Proposed(_order, _proposal, At));
        await ApplyAsync(OrderEvents.Proposed(_order, second, At.AddMinutes(1)));
        (await ReadAsync()).Proposal.ShouldNotBeNull().ProposalId.ShouldBe(second);

        await EndAsync(accepted: false);

        (await ReadAsync()).Proposal.ShouldNotBeNull().ProposalId.ShouldBe(second);
    }

    [Fact]
    public async Task A_proposal_before_its_orders_placement_waits_on_a_row_with_no_owner()
    {
        Guid order = Guid.CreateVersion7();

        await ApplyAsync(OrderEvents.Proposed(order, _proposal, At));
        (await fixture.OrderAsync(order)).ShouldNotBeNull().CustomerId.ShouldBeNull();
        await ApplyAsync(OrderEvents.Placed(order, _buyer, At.AddMinutes(-1)));

        (await Reader.FindAsync(_buyer, order, locale: null, Ct)).Value.Proposal.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_proposal_whose_currency_cannot_be_stored_is_not_shown()
    {
        await ApplyAsync(OrderEvents.Proposed(_order, _proposal, At) with { Currency = "POUNDS" });

        (await ReadAsync()).Proposal.ShouldBeNull();
    }

    [Fact]
    public async Task The_wire_carries_the_proposal_on_the_detail_and_not_on_the_list()
    {
        await ApplyAsync(OrderEvents.Proposed(_order, _proposal, At));
        using HttpClient client = fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, _buyer.ToString());

        using JsonDocument page = JsonDocument.Parse(await client.GetStringAsync("/v1/orders", Ct));
        using JsonDocument detail = JsonDocument.Parse(await client.GetStringAsync($"/v1/orders/{_order}", Ct));

        page.RootElement.GetProperty("items")[0].TryGetProperty("proposal", out _).ShouldBeFalse();
        JsonElement proposal = detail.RootElement.GetProperty("proposal");
        Names(proposal).ShouldBe(["expiresAt", "lines", "payment", "proposalId", "proposedAt", "total"]);
        Names(proposal.GetProperty("lines")[0]).ShouldBe(
        [
            "currentQuantity",
            "lineTotal",
            "productId",
            "productName",
            "quantity",
            "replacesProductId",
            "unit",
            "unitPrice"
        ]);
    }

    [Fact]
    public async Task Part_of_a_proposal_is_refused_and_an_order_takes_its_proposals_with_it()
    {
        SqlException refused = await Should.ThrowAsync<SqlException>(() => fixture.ExecuteAsync(
            "INSERT INTO bff.OrderProposals (OrderId, ProposalId, ProposedAt) VALUES ({0}, {1}, {2});",
            _order,
            Guid.CreateVersion7(),
            At));
        refused.Message.ShouldContain("CK_OrderProposals_Proposed");

        await ApplyAsync(OrderEvents.Proposed(_order, _proposal, At));
        await fixture.ExecuteAsync("DELETE FROM bff.Orders WHERE OrderId = {0}", _order);

        (await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM bff.OrderProposals")).ShouldBe(0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_accepted_one_that_waits_for_its_payment_says_what_it_waits_for(bool proposedFirst)
    {
        OrderAmendmentProposed proposed = OrderEvents.Proposed(_order, _proposal, At);
        if (proposedFirst)
            await ApplyAsync(proposed);
        await ApplyAsync(AwaitingPayment());
        if (!proposedFirst)
            await ApplyAsync(proposed);

        ProposalFacts shown = (await ReadAsync()).Proposal.ShouldNotBeNull();
        shown.ProposalId.ShouldBe(_proposal);
        shown.Payment.ShouldBe(new ProposalPayment(new Money(5.20m, OrderEvents.Currency), 1, At.AddMinutes(6)));

        await EndAsync(accepted: false);
        (await ReadAsync()).Proposal.ShouldBeNull("unpaid, withdrawn or cancelled alike");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_amendment_its_payment_applied_ends_it_in_either_order(bool acceptedFirst)
    {
        OrderAmended amended = OrderEvents.Amended(_order, At.AddMinutes(2)) with { SupplementSequence = 1 };
        await ApplyAsync(OrderEvents.Proposed(_order, _proposal, At));
        if (acceptedFirst)
            await ApplyAsync(AwaitingPayment());
        await ApplyAsync(amended);
        if (!acceptedFirst)
            await ApplyAsync(AwaitingPayment());

        (await ReadAsync()).Proposal.ShouldBeNull();

        var second = Guid.CreateVersion7();
        await ApplyAsync(OrderEvents.Proposed(_order, second, At.AddMinutes(3)));
        await ApplyAsync(AwaitingPayment() with { ProposalId = second, SupplementSequence = 2 });
        (await ReadAsync()).Proposal.ShouldNotBeNull().Payment!.Sequence.ShouldBe(2, "the first's payment ended one");
    }

    [Fact]
    public async Task An_amendment_overtaken_by_a_later_one_still_ends_the_proposal_it_was()
    {
        await ApplyAsync(OrderEvents.Proposed(_order, _proposal, At));
        await ApplyAsync(AwaitingPayment());
        await ApplyAsync(OrderEvents.Amended(_order, At.AddMinutes(4), revision: 2, quantity: 1));

        await ApplyAsync(OrderEvents.Amended(_order, At.AddMinutes(2)) with { SupplementSequence = 1 });

        OrderDetail detail = await ReadAsync();
        detail.Proposal.ShouldBeNull();
        detail.Lines.ShouldHaveSingleItem().Quantity.ShouldBe(1, "the later revision's lines stand");
    }

    [Fact]
    public async Task The_action_of_a_supplement_is_not_shown_as_the_first_payments()
    {
        await ApplyAsync(OrderEvents.ActionRequired(_order, At) with { Sequence = 1 });
        (await ReadAsync()).PaymentAction.ShouldBeNull();

        await ApplyAsync(OrderEvents.ActionRequired(_order, At));
        (await ReadAsync()).PaymentAction.ShouldNotBeNull();
    }

    private OrderAmendmentAccepted AwaitingPayment() =>
        OrderEvents.ProposalAccepted(_order, _proposal, At.AddMinutes(1)) with
        {
            SupplementAmount = 5.20m,
            SupplementSequence = 1,
            SupplementExpiresAt = At.AddMinutes(6)
        };

    private static string[] Names(JsonElement element) =>
        [.. element.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)];

    private Task EndAsync(bool accepted) =>
        accepted
            ? ApplyAsync(OrderEvents.ProposalAccepted(_order, _proposal, At.AddMinutes(1)))
            : ApplyAsync(OrderEvents.ProposalClosed(_order, _proposal, At.AddMinutes(1)));

    private async Task<OrderDetail> ReadAsync(string? locale = null) =>
        (await Reader.FindAsync(_buyer, _order, locale, Ct)).Value;

    private OrderReader Reader => fixture.Factory.Services.GetRequiredService<OrderReader>();

    private async Task ApplyAsync<T>(T message)
        where T : class
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        foreach (IIntegrationEventHandler<T> handler in
            scope.ServiceProvider.GetServices<IIntegrationEventHandler<T>>())
        {
            await handler.HandleAsync(message, Ct);
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
}
