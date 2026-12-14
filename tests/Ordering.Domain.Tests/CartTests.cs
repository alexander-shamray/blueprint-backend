using Common.Domain;
using Ordering.Domain.Carts;
using Ordering.Domain.Orders;
using Shouldly;
using Xunit;

namespace Ordering.Domain.Tests;

/// <summary>What moves a cart's version and what does not (ADR-349).</summary>
public class CartTests
{
    private static readonly DateTimeOffset Opened = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset Later = Opened.AddHours(1);

    private static readonly ProductId Cheese = new(Guid.CreateVersion7());

    private static readonly ProductId Lamp = new(Guid.CreateVersion7());

    private static readonly CartDestination Home = new("050000", "Almaty", "KZ");

    private readonly Cart _cart = Cart.Open(new CustomerId(Guid.CreateVersion7()), "eur", Opened);

    [Fact]
    public void A_product_set_again_keeps_its_place_at_the_new_quantity()
    {
        _cart.Set(Cheese, 1m, "EUR", Opened);
        _cart.Set(Lamp, 1m, "EUR", Opened);

        _cart.Set(Cheese, 3m, "EUR", Later);

        _cart.Lines.ShouldBe([new CartLine(Cheese, 3m), new CartLine(Lamp, 1m)]);
        _cart.Version.ShouldBe(3);
        _cart.ChangedAt.ShouldBe(Later);
        _cart.Currency.ShouldBe("EUR", "as money spells it, whichever case the client sent");
    }

    [Fact]
    public void A_repeat_of_any_change_moves_neither_the_version_nor_the_time()
    {
        _cart.Set(Cheese, 1m, "EUR", Opened);
        _cart.SetTerms("EUR", ["SPRING", "SPRING"], Home, Opened);
        _cart.Codes.ShouldBe(["SPRING"]);
        long version = _cart.Version;

        _cart.Set(Cheese, 1m, "eur", Later);
        _cart.SetTerms("eur", ["SPRING"], Home with { }, Later);
        _cart.Remove(Lamp, Later);

        _cart.Version.ShouldBe(version);
        _cart.ChangedAt.ShouldBe(Opened, "an abandoned cart is one nobody changes, however often it is sent");
    }

    [Fact]
    public void A_cart_opened_with_its_currency_alone_is_no_longer_at_the_version_of_no_cart()
    {
        _cart.SetTerms("EUR", [], null, Opened);
        _cart.Version.ShouldBe(1);

        _cart.SetTerms("EUR", [], null, Later);
        _cart.Version.ShouldBe(1);
    }

    [Fact]
    public void The_currency_alone_is_a_change_since_every_figure_shown_moves_with_it()
    {
        _cart.Set(Cheese, 1m, "EUR", Opened);

        _cart.Set(Cheese, 1m, "KZT", Later);

        _cart.Version.ShouldBe(2);
        _cart.Currency.ShouldBe("KZT");
    }

    [Fact]
    public void An_emptied_cart_holds_nothing_and_goes_on_from_its_version()
    {
        _cart.Set(Cheese, 1m, "EUR", Opened);
        _cart.SetTerms("EUR", ["SPRING"], Home, Opened);

        _cart.Empty(Later);

        _cart.Lines.ShouldBeEmpty();
        _cart.Codes.ShouldBeEmpty();
        _cart.Destination.ShouldBeNull();
        _cart.Version.ShouldBe(3, "a version that started again could be mistaken for the first cart's");

        _cart.Empty(Later);
        _cart.Version.ShouldBe(3);
    }

    [Fact]
    public void A_cart_is_at_a_version_only_with_its_own_lines_in_any_order()
    {
        _cart.Set(Cheese, 1.5m, "EUR", Opened);
        _cart.Set(Lamp, 2m, "EUR", Opened);

        _cart.IsAt(2, [new CartLine(Lamp, 2m), new CartLine(Cheese, 1.50m)]).ShouldBeTrue();
        _cart.IsAt(1, [new CartLine(Lamp, 2m), new CartLine(Cheese, 1.5m)]).ShouldBeFalse();
        _cart.IsAt(2, [new CartLine(Lamp, 2m)]).ShouldBeFalse();
        _cart.IsAt(2, [new CartLine(Lamp, 2m), new CartLine(Cheese, 1m)]).ShouldBeFalse();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_line_of_nothing_is_refused(int quantity) =>
        Should.Throw<DomainException>(() => _cart.Set(Cheese, quantity, "EUR", Opened));
}
