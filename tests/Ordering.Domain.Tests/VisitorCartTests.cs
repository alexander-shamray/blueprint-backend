using Ordering.Domain.Carts;
using Ordering.Domain.Orders;
using Shouldly;
using Xunit;

namespace Ordering.Domain.Tests;

/// <summary>What a customer's cart takes from the one they filled as a visitor (ADR-350).</summary>
public class VisitorCartTests
{
    private const int MaxLines = 4;

    private const int MaxCodes = 2;

    private static readonly DateTimeOffset Opened = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset Later = Opened.AddHours(1);

    private static readonly ProductId Cheese = new(Guid.CreateVersion7());

    private static readonly ProductId Lamp = new(Guid.CreateVersion7());

    private static readonly ProductId Chair = new(Guid.CreateVersion7());

    private static readonly CartDestination Home = new("050000", "Almaty", "KZ");

    private static readonly CartDestination Work = new("010000", "Astana", "KZ");

    private readonly Cart _cart = Cart.Open(new CustomerId(Guid.CreateVersion7()), "EUR", Opened);

    private readonly VisitorCart _visitor =
        VisitorCart.Open(new VisitorCartKey("AB"), "KZT", Opened);

    [Fact]
    public void A_product_in_both_takes_the_larger_quantity_and_one_the_visitor_had_is_appended()
    {
        _cart.Set(Cheese, 1m, "EUR", Opened);
        _cart.Set(Lamp, 3m, "EUR", Opened);
        _visitor.Set(Chair, 1m, "KZT", Opened);
        _visitor.Set(Lamp, 2m, "KZT", Opened);
        _visitor.Set(Cheese, 1.5m, "KZT", Opened);

        CartLeftOut left = _cart.Merge(_visitor, MaxLines, MaxCodes, Later);

        _cart.Lines.ShouldBe([new CartLine(Cheese, 1.5m), new CartLine(Lamp, 3m), new CartLine(Chair, 1m)]);
        _cart.Version.ShouldBe(3, "one change, whatever it took in");
        _cart.ChangedAt.ShouldBe(Later);
        left.Products.ShouldBeEmpty();
        left.Codes.ShouldBeEmpty();
    }

    [Fact]
    public void The_customers_currency_and_destination_win_and_the_codes_are_both_carts()
    {
        _cart.SetTerms("EUR", ["SPRING"], Home, Opened);
        _visitor.SetTerms("KZT", ["SPRING", "WELCOME"], Work, Opened);

        _cart.Merge(_visitor, MaxLines, MaxCodes, Later);

        _cart.Currency.ShouldBe("EUR");
        _cart.Destination.ShouldBe(Home);
        _cart.Codes.ShouldBe(["SPRING", "WELCOME"]);
    }

    [Fact]
    public void A_customer_who_named_no_destination_takes_the_visitors()
    {
        _visitor.SetTerms("KZT", [], Work, Opened);

        _cart.Merge(_visitor, MaxLines, MaxCodes, Later);

        _cart.Destination.ShouldBe(Work);
        _cart.Destination.ShouldNotBeSameAs(_visitor.Destination, "each row's destination is tracked as its own");
    }

    [Fact]
    public void What_finds_no_room_is_the_visitors_and_is_named()
    {
        for (int i = 1; i < MaxLines; i++)
            _cart.Set(new ProductId(Guid.CreateVersion7()), 1m, "EUR", Opened);
        _cart.SetTerms("EUR", ["SPRING"], null, Opened);
        ProductId[] held = [.. _cart.Lines.Select(l => l.Product)];
        _visitor.Set(Cheese, 1m, "KZT", Opened);
        _visitor.Set(Lamp, 1m, "KZT", Opened);
        _visitor.Set(Chair, 1m, "KZT", Opened);
        _visitor.SetTerms("KZT", ["WELCOME", "SUMMER"], null, Opened);

        CartLeftOut left = _cart.Merge(_visitor, MaxLines, MaxCodes, Later);

        _cart.Lines.Select(l => l.Product).ShouldBe([.. held, Cheese]);
        _cart.Codes.ShouldBe(["SPRING", "WELCOME"]);
        left.Products.ShouldBe([Lamp, Chair]);
        left.Codes.ShouldBe(["SUMMER"]);
    }
}
