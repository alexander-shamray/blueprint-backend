using Common.Domain;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Shouldly;
using Xunit;

namespace Ordering.Domain.Tests;

/// <summary><see cref="Order.StartPacking"/>: one packer holds a confirmed order until it lapses (ADR-330).</summary>
public class OrderPackingClaimTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);

    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(30);

    private static readonly PackerId Alice = new(Guid.Parse("11111111-1111-1111-1111-111111111111"));

    private static readonly PackerId Bob = new(Guid.Parse("22222222-2222-2222-2222-222222222222"));

    [Fact]
    public void A_claim_holds_until_the_timeout_and_not_at_it()
    {
        Order order = AConfirmedOrder();

        order.StartPacking(Alice, Now, Timeout);

        order.PackerAt(Now, Timeout).ShouldBe(Alice);
        order.PackerAt(Now + Timeout - TimeSpan.FromTicks(1), Timeout).ShouldBe(Alice);
        order.PackerAt(Now + Timeout, Timeout).ShouldBeNull();
        order.DomainEvents.ShouldBeEmpty("a claim is nobody's fact but the workspace's");
    }

    [Fact]
    public void Another_packer_is_refused_while_the_claim_lives_and_takes_the_order_once_it_lapses()
    {
        Order order = AConfirmedOrder();
        order.StartPacking(Alice, Now, Timeout);

        Should.Throw<DomainException>(() => order.StartPacking(Bob, Now.AddMinutes(29), Timeout));
        order.PackerAt(Now.AddMinutes(29), Timeout).ShouldBe(Alice);

        order.StartPacking(Bob, Now + Timeout, Timeout);
        order.PackerAt(Now + Timeout, Timeout).ShouldBe(Bob);
    }

    [Fact]
    public void Taking_the_claim_again_runs_it_on_from_there()
    {
        Order order = AConfirmedOrder();
        order.StartPacking(Alice, Now, Timeout);

        order.StartPacking(Alice, Now.AddMinutes(20), Timeout);

        order.PackerAt(Now.AddMinutes(49), Timeout).ShouldBe(Alice);
    }

    [Fact]
    public void A_released_order_is_anybodys()
    {
        Order order = AConfirmedOrder();
        order.StartPacking(Alice, Now, Timeout);

        order.ReleasePacking();

        order.PackerAt(Now, Timeout).ShouldBeNull();
        order.StartPacking(Bob, Now, Timeout);
    }

    [Fact]
    public void Only_a_confirmed_order_is_claimed()
    {
        Order placed = APlacedOrder();
        Should.Throw<DomainException>(() => placed.StartPacking(Alice, Now, Timeout));

        Order packed = AConfirmedOrder();
        packed.MarkPacked(Now);
        Should.Throw<DomainException>(() => packed.StartPacking(Alice, Now, Timeout));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Packing_or_cancelling_the_order_forgets_who_held_it(bool packed)
    {
        Order order = AConfirmedOrder();
        order.StartPacking(Alice, Now, Timeout);

        if (packed)
            order.MarkPacked(Now);
        else
            order.Cancel(CancellationReason.CustomerRequest, CancellationOrigin.User, Now);

        order.PackerAt(Now, Timeout).ShouldBeNull();
    }

    private static Order APlacedOrder() =>
        Order.Place(
            new CustomerId(Guid.CreateVersion7()),
            Address.Of("1 Test Street", null, "Almaty", "050000", "KZ"),
            [new(ProductId.New(), UnitsOfMeasure.Piece, 1m, Money.Of(10m, "EUR"), 0m)],
            "EUR",
            [],
            Now);

    private static Order AConfirmedOrder()
    {
        Order order = APlacedOrder();
        order.ConfirmStock(Now);
        order.ConfirmPayment(PaymentReference.Of("pay-1"), Now);
        order.ClearDomainEvents();
        return order;
    }
}
