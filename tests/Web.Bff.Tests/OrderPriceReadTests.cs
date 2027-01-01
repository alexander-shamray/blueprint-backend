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

/// <summary>ADR-416's held price and price proposal from their events to the buyer's detail, over the real schema.
/// </summary>
[Collection(nameof(BffIntegrationCollection))]
public sealed class OrderPriceReadTests(BffServiceFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset At = new(2026, 12, 28, 9, 0, 0, TimeSpan.Zero);

    private readonly Guid _buyer = Guid.CreateVersion7();

    private readonly Guid _order = Guid.CreateVersion7();

    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();
        await ApplyAsync(OrderEvents.PlacedInParts(_order, _buyer, At.AddMinutes(-10)));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task An_open_price_proposal_is_shown_beside_the_price_that_is_held()
    {
        await ApplyAsync(OrderEvents.PriceHoldExtended(_order, At, At.AddMinutes(20)));
        await ApplyAsync(OrderEvents.PriceProposed(_order, At));

        OrderDetail detail = await ReadAsync();
        detail.PriceHeldUntil.ShouldBe(At.AddMinutes(20));
        detail.Proposal.ShouldBeNull("an amendment's proposal is another question");
        detail.Total.ShouldBe(Gbp(59.47m), "the order has not changed");
        PriceProposalFacts price = detail.PriceProposal.ShouldNotBeNull();
        price.ProposalId.ShouldBe(OrderEvents.PriceProposal);
        price.HeldTotal.ShouldBe(Gbp(59.47m));
        price.Total.ShouldBe(Gbp(73.47m));
        price.HeldAuthorisation.ShouldBe(Gbp(OrderEvents.AuthorisationAmount));
        price.Authorisation.ShouldBe(Gbp(80m));
        price.ExpiresAt.ShouldBe(At.AddMinutes(5));
        price.Lines.ShouldBe(
            [new ProposedPriceFacts(OrderEvents.LampLine, OrderEvents.Lamp, Gbp(19.99m), Gbp(24.99m))]);
    }

    [Theory]
    [InlineData(PriceProposalOutcomes.Accepted)]
    [InlineData(PriceProposalOutcomes.Declined)]
    [InlineData(PriceProposalOutcomes.Unanswered)]
    [InlineData("a_later_code")]
    public async Task A_price_proposal_that_ended_is_shown_no_more_whichever_event_came_first(string outcome)
    {
        await ApplyAsync(OrderEvents.PriceProposed(_order, At));
        DateTimeOffset open = (await fixture.OrderAsync(_order))!.AsOf;
        await ApplyAsync(OrderEvents.PriceProposalClosed(_order, At.AddMinutes(1), outcome));

        (await ReadAsync()).PriceProposal.ShouldBeNull();
        (await fixture.OrderAsync(_order))!.AsOf.ShouldBeGreaterThan(open, "an open stream has to send the change");

        var other = Guid.CreateVersion7();
        await ApplyAsync(OrderEvents.PlacedInParts(other, _buyer, At));
        await ApplyAsync(OrderEvents.PriceProposalClosed(other, At.AddMinutes(1), outcome));
        await ApplyAsync(OrderEvents.PriceProposed(other, At));
        (await ReadAsync(other)).PriceProposal.ShouldBeNull("its end came first");
    }

    [Fact]
    public async Task A_price_the_order_already_has_is_not_put_to_its_buyer_again()
    {
        await ApplyAsync(OrderEvents.PriceProposed(_order, At));
        await ApplyAsync(OrderEvents.Repriced(_order, At.AddMinutes(1)));

        OrderDetail detail = await ReadAsync();
        detail.PriceProposal.ShouldBeNull("the proposal's own end is still on its way");
        detail.Total.ShouldBe(Gbp(73.47m));
        detail.AuthorisationAmount.ShouldBe(Gbp(80m));
        detail.PriceHeldUntil.ShouldBe(At.AddMinutes(31));
    }

    [Theory]
    [InlineData("authorised")]
    [InlineData("confirmed")]
    [InlineData("cancelled")]
    public async Task What_an_order_no_longer_waiting_on_its_payment_hides_does_not_move_its_instant(string step)
    {
        await (step switch
        {
            "authorised" => ApplyAsync(OrderEvents.Authorised(_order, At)),
            "confirmed" => ApplyAsync(OrderEvents.Confirmed(_order, _buyer, At)),
            _ => ApplyAsync(OrderEvents.Cancelled(_order, _buyer, At))
        });
        DateTimeOffset before = (await fixture.OrderAsync(_order))!.AsOf;

        await ApplyAsync(OrderEvents.PriceHoldExtended(_order, At, At.AddMinutes(20)));
        await ApplyAsync(OrderEvents.PriceProposed(_order, At));
        (await fixture.OrderAsync(_order))!.AsOf.ShouldBe(before, "ADR-261: no response shows either");
        await ApplyAsync(OrderEvents.PriceProposalClosed(_order, At.AddMinutes(1), PriceProposalOutcomes.Unanswered));

        (await fixture.OrderAsync(_order))!.AsOf.ShouldBe(before, "ADR-261: no response shows its end");
        OrderDetail detail = await ReadAsync();
        detail.PriceHeldUntil.ShouldBeNull();
        detail.PriceProposal.ShouldBeNull();
    }

    [Fact]
    public async Task Another_buyer_is_shown_neither()
    {
        await ApplyAsync(OrderEvents.PriceProposed(_order, At));

        (await Reader.FindAsync(Guid.CreateVersion7(), _order, locale: null, Ct)).IsFailure.ShouldBeTrue();
    }

    [Fact]
    public async Task The_wire_carries_both_on_the_detail_and_neither_on_the_list()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, _buyer.ToString());
        using JsonDocument before = JsonDocument.Parse(await client.GetStringAsync($"/v1/orders/{_order}", Ct));
        before.RootElement.GetProperty("priceProposal").ValueKind.ShouldBe(JsonValueKind.Null);

        await ApplyAsync(OrderEvents.PriceProposed(_order, At));
        using JsonDocument page = JsonDocument.Parse(await client.GetStringAsync("/v1/orders", Ct));
        using JsonDocument detail = JsonDocument.Parse(await client.GetStringAsync($"/v1/orders/{_order}", Ct));

        Names(page.RootElement.GetProperty("items")[0]).ShouldNotContain("priceProposal");
        Names(page.RootElement.GetProperty("items")[0]).ShouldNotContain("priceHeldUntil");
        Names(detail.RootElement).ShouldContain("priceHeldUntil");
        JsonElement proposal = detail.RootElement.GetProperty("priceProposal");
        Names(proposal).ShouldBe(
            ["authorisation", "expiresAt", "heldAuthorisation", "heldTotal", "lines", "proposalId", "total"]);
        Names(proposal.GetProperty("lines")[0]).ShouldBe(["heldUnitPrice", "lineId", "productId", "unitPrice"]);
    }

    [Fact]
    public async Task Part_of_a_price_proposal_is_refused_and_an_order_takes_its_price_proposals_with_it()
    {
        SqlException refused = await Should.ThrowAsync<SqlException>(() => fixture.ExecuteAsync(
            "INSERT INTO bff.OrderPriceProposals (OrderId, ProposalId, ProposedAt) VALUES ({0}, {1}, {2});",
            _order,
            Guid.CreateVersion7(),
            At));
        refused.Message.ShouldContain("CK_OrderPriceProposals_Proposed");

        await ApplyAsync(OrderEvents.PriceProposed(_order, At));
        await fixture.ExecuteAsync("DELETE FROM bff.Orders WHERE OrderId = {0}", _order);

        (await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM bff.OrderPriceProposals")).ShouldBe(0);
    }

    private static Money Gbp(decimal amount) => new(amount, OrderEvents.Currency);

    private static string[] Names(JsonElement element) =>
        [.. element.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)];

    private async Task<OrderDetail> ReadAsync(Guid? order = null) =>
        (await Reader.FindAsync(_buyer, order ?? _order, locale: null, Ct)).Value;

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
