using Ordering.Domain.Carts;
using Ordering.Domain.Orders;
using Shouldly;
using Xunit;

namespace Ordering.Domain.Tests;

/// <summary>What a share keeps, what a copy of it becomes and what its return says (ADR-355).</summary>
public class SharedCartTests
{
    private static readonly DateTimeOffset Opened = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset Later = Opened.AddHours(1);

    private static readonly ProductId Cheese = new(Guid.CreateVersion7());

    private static readonly ProductId Lamp = new(Guid.CreateVersion7());

    private static readonly ProductId Chair = new(Guid.CreateVersion7());

    private static readonly CartDestination Home = new("050000", "Almaty", "KZ");

    private readonly Cart _sender = Cart.Open(new CustomerId(Guid.CreateVersion7()), "EUR", Opened);

    private readonly Cart _copy = Cart.Open(new CustomerId(Guid.CreateVersion7()), "KZT", Opened);

    [Fact]
    public void What_was_shared_does_not_follow_the_cart_it_was_taken_from()
    {
        SharedCart shared = Share();

        _sender.Set(Cheese, 9m, "EUR", Later);

        shared.Lines.ShouldBe([new CartLine(Cheese, 1.5m), new CartLine(Lamp, 1m)]);
        shared.Shows(_sender).ShouldBeFalse();
        shared.IsOpenAt(Later.AddTicks(-1)).ShouldBeTrue();
        shared.IsOpenAt(Later).ShouldBeFalse();
    }

    [Fact]
    public void A_copy_takes_the_lines_and_keeps_what_its_own_customer_is_priced_by()
    {
        _copy.Set(Chair, 1m, "KZT", Opened);
        _copy.SetTerms("KZT", ["SPRING"], Home, Opened);
        SharedCart shared = Share();

        _copy.Adopt(shared, Later);

        _copy.CopyOf.ShouldBe(shared.Key);
        _copy.Lines.ShouldBe(shared.Lines);
        _copy.Currency.ShouldBe("KZT");
        _copy.Codes.ShouldBe(["SPRING"]);
        _copy.Destination.ShouldBe(Home);
        _copy.Version.ShouldBe(3);
    }

    [Fact]
    public void A_copy_edited_is_still_one_and_a_cart_emptied_is_not()
    {
        _copy.Adopt(Share(), Opened);

        _copy.Set(Chair, 1m, "KZT", Later);
        _copy.CopyOf.ShouldNotBeNull();

        _copy.Empty(Later);
        _copy.CopyOf.ShouldBeNull("an order empties it so, and what comes next is nobody's copy");
    }

    [Fact]
    public void Becoming_a_copy_or_ceasing_to_be_one_moves_the_version_though_no_line_changes()
    {
        SharedCart shared = Share();
        _copy.Set(Cheese, 1.5m, "KZT", Opened);
        _copy.Set(Lamp, 1m, "KZT", Opened);
        _copy.Lines.ShouldBe(shared.Lines);

        _copy.Adopt(shared, Later);
        (_copy.Version, _copy.ChangedAt).ShouldBe((3, Later));
        _copy.Adopt(shared, Later);
        _copy.Version.ShouldBe(3, "a repeat changes nothing");

        _copy.Remove(Cheese, Later);
        _copy.Remove(Lamp, Later);
        _copy.Empty(Later);
        _copy.Version.ShouldBe(6);
        _copy.Empty(Later);
        _copy.Version.ShouldBe(6, "a repeat changes nothing");
    }

    [Fact]
    public void A_return_holds_each_product_changed_added_or_taken_out_and_no_other()
    {
        _sender.Set(Chair, 2m, "EUR", Opened);
        SharedCart shared = Share();
        ProductId shelf = new(Guid.CreateVersion7());
        _copy.Adopt(shared, Opened);
        _copy.Set(Cheese, 2m, "KZT", Opened);
        _copy.Remove(Lamp, Opened);
        _copy.Set(shelf, 1m, "KZT", Opened);

        ReturnedCart returned = ReturnedCart.Of(shared, _copy, Later);

        returned.Differences.ShouldBe(
            [
                new CartDifference(Cheese, 1.5m, 2m),
                new CartDifference(Lamp, 1m, null),
                new CartDifference(shelf, null, 1m)
            ]);
        (returned.Sender, returned.Recipient).ShouldBe((_sender.CustomerId, _copy.CustomerId));
        returned.ReturnedAt.ShouldBe(Later);
    }

    [Fact]
    public void A_copy_taken_afresh_is_not_taken_for_the_one_returned_before_though_its_version_is_the_same()
    {
        SharedCart shared = Share();
        _copy.Adopt(shared, Opened);
        _copy.Set(Chair, 1m, "KZT", Opened);
        ReturnedCart returned = ReturnedCart.Of(shared, _copy, Opened);

        // The first was deleted as abandoned, and its versions with it.
        Cart afresh = Cart.Open(_copy.CustomerId, "KZT", Later);
        afresh.Adopt(shared, Later);
        afresh.Remove(Lamp, Later);
        afresh.Version.ShouldBe(_copy.Version);

        returned.Replace(shared, afresh, Later);

        returned.Differences.ShouldBe([new CartDifference(Lamp, 1m, null)]);
    }

    [Fact]
    public void A_return_repeated_brings_back_nothing_settled_and_one_edited_since_replaces_it()
    {
        SharedCart shared = Share();
        _copy.Adopt(shared, Opened);
        _copy.Set(Cheese, 2m, "KZT", Opened);
        _copy.Remove(Lamp, Opened);
        ReturnedCart returned = ReturnedCart.Of(shared, _copy, Opened);
        returned.Settle(Cheese);

        returned.Replace(shared, _copy, Later);

        returned.Differences.ShouldHaveSingleItem().Product.ShouldBe(Lamp);
        returned.ReturnedAt.ShouldBe(Opened);

        _copy.Set(Cheese, 3m, "KZT", Later);
        _copy.Set(Cheese, 2m, "KZT", Later);
        returned.Replace(shared, _copy, Later);

        returned.Differences.ShouldHaveSingleItem("the copy changed and what it returns did not")
            .Product.ShouldBe(Lamp);

        _copy.Set(Cheese, 3m, "KZT", Later);
        returned.Replace(shared, _copy, Later);

        returned.Differences.ShouldBe([new CartDifference(Cheese, 1.5m, 3m), new CartDifference(Lamp, 1m, null)]);
        returned.ReturnedAt.ShouldBe(Later);
    }

    private SharedCart Share()
    {
        _sender.Set(Cheese, 1.5m, "EUR", Opened);
        _sender.Set(Lamp, 1m, "EUR", Opened);

        return SharedCart.Of(_sender, new SharedCartKey("AB"), Later);
    }
}
