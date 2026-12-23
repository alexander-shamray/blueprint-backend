using Common.Domain;
using Exchange.Domain.Sales;
using Shouldly;
using Xunit;

namespace Exchange.Domain.Tests;

/// <summary>What an order's documents say, and what each answer and each later event makes of them (ADR-370).</summary>
public sealed class SaleOrderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private static readonly Guid Shop = Guid.Parse("0199e0a0-0000-7000-8000-000000000011");
    private static readonly Guid Other = Guid.Parse("0199e0a0-0000-7000-8000-000000000012");
    private static readonly Guid Milk = Guid.Parse("0199e0a0-0000-7000-8000-000000000021");
    private static readonly Guid Apple = Guid.Parse("0199e0a0-0000-7000-8000-000000000022");

    private static readonly SaleRefusal Refusal = new("other", "No.");

    private static readonly Dictionary<Guid, string> Names = new() { [Milk] = "MILK", [Apple] = "APPLE" };

    private readonly SaleOrder _order = new(new OrderId(Guid.CreateVersion7()));

    [Fact]
    public void An_order_is_filled_from_the_counted_locations_something_was_taken_at()
    {
        _order.Pack(Sale(Line(Milk, Other, 1m), Line(Apple, Shop, 1m), Line(Apple, null, 1m)));

        _order.FilledFrom(new HashSet<Guid> { Shop, Other }).ShouldBe([Shop, Other]);
        _order.FilledFrom(new HashSet<Guid> { Other }).ShouldBe([Other]);

        SaleOrder nothing = new(new OrderId(Guid.CreateVersion7()));
        nothing.Pack(Sale(Line(Milk, Shop, 0m)));
        nothing.FilledFrom(new HashSet<Guid> { Shop }).ShouldBeEmpty("nothing of it left the shelf");
    }

    [Fact]
    public void The_charges_are_on_the_first_document_alone_and_each_total_is_of_its_own_content()
    {
        _order.Pack(Sale(Line(Milk, Shop, 2m, price: 1.29m, discount: 0.08m), Line(Apple, Other, 1.5m, price: 3.49m)));

        Write((Shop, 7), (Other, 3));

        _order.AwaitsDocuments.ShouldBeFalse();
        _order.Packed.ShouldBeNull();
        _order.Documents.Select(d => (d.LocationId, d.Number, d.State)).ShouldBe(
            [(Shop, 7, DocumentState.Queued), (Other, 3, DocumentState.Queued)]);

        DocumentContent first = _order.Documents[0].Content;
        first.Charges.ShouldHaveSingleItem().Kind.ShouldBe("delivery");
        first.Lines.ShouldHaveSingleItem().ExternalId.ShouldBe("MILK");
        first.Total.ShouldBe(2.58m - 0.08m + 4m);

        DocumentContent second = _order.Documents[1].Content;
        second.Charges.ShouldBeEmpty();
        second.Total.ShouldBe(second.Lines.ShouldHaveSingleItem().Amount);
    }

    [Theory]
    [InlineData(true, 10)]
    [InlineData(false, 12)]
    public void Tax_is_added_to_the_total_only_where_prices_exclude_it(bool included, int total)
    {
        PackedLine line = Line(Milk, Shop, 1m, price: 10m) with { Tax = new SaleTax("standard", 0.2m, 2m) };
        _order.Pack(Sale(line) with { PricesIncludeTax = included, Charges = [] });

        Write((Shop, 1));

        _order.Documents[0].Content.Total.ShouldBe(total);
        _order.Documents[0].Content.PricesIncludeTax.ShouldBe(included);
    }

    [Fact]
    public void A_document_with_nothing_taxed_does_not_say_whether_prices_include_it()
    {
        _order.Pack(Sale(Line(Milk, Shop, 1m)) with { PricesIncludeTax = true });

        Write((Shop, 1));

        _order.Documents[0].Content.PricesIncludeTax.ShouldBeNull();
    }

    [Fact]
    public void A_product_the_source_has_no_name_for_makes_its_document_a_refusal_until_it_has_one()
    {
        _order.Pack(Sale(Line(Milk, Shop, 1m)));
        _order.Write([(Shop, 1)], new Dictionary<Guid, string>(), Now);

        SaleDocument refused = _order.Documents.ShouldHaveSingleItem();
        refused.State.ShouldBe(DocumentState.Refused);
        refused.RefusalReason.ShouldBe(SaleRefusal.ProductUnknown);

        SaleDocument again = _order.Resend(refused.Id, 2, Names, Now);

        refused.State.ShouldBe(DocumentState.Replaced);
        refused.ReplacedBy.ShouldBe(again.Id);
        again.State.ShouldBe(DocumentState.Queued);
        again.Content.Lines[0].ExternalId.ShouldBe("MILK");
        again.Content.Charges.Count.ShouldBe(1, "a document sent again says all that the first did");
    }

    [Fact]
    public void A_packing_that_comes_twice_or_after_the_cancellation_writes_nothing_more()
    {
        _order.Pack(Sale(Line(Milk, Shop, 1m)));
        Write((Shop, 1));
        _order.Pack(Sale(Line(Milk, Shop, 5m)));
        _order.AwaitsDocuments.ShouldBeFalse();

        SaleOrder cancelled = new(new OrderId(Guid.CreateVersion7()));
        cancelled.Cancel(Now, Now);
        cancelled.Pack(Sale(Line(Milk, Shop, 1m)));

        cancelled.AwaitsDocuments.ShouldBeFalse();
        cancelled.PackedAt.ShouldNotBeNull();
        Should.Throw<DomainException>(() => cancelled.Write([(Shop, 1)], Names, Now));
    }

    [Fact]
    public void Statuses_are_owed_once_the_document_is_taken_in_the_order_they_happened()
    {
        SaleDocument document = Written();
        _order.Cancel(Now.AddHours(2), Now);
        _order.Deliver(Now.AddHours(1));
        document.State.ShouldBe(DocumentState.Queued, "the sale is told before it is taken back");
        document.NextStatus.ShouldBeNull();

        _order.Answered(document.Id, null, Now);
        (document.NextStatus, document.NextStatusAt).ShouldBe((SaleStatus.Delivered, Now.AddHours(1)));

        _order.StatusAnswered(document.Id, Now.AddHours(1), null);
        (document.NextStatus, document.NextStatusAt).ShouldBe((SaleStatus.Cancelled, Now.AddHours(2)));

        _order.StatusAnswered(document.Id, Now.AddHours(2), null);
        document.NextStatus.ShouldBeNull();
    }

    [Fact]
    public void A_status_older_than_the_last_one_answered_is_not_sent_after_it()
    {
        SaleDocument document = Written();
        _order.Answered(document.Id, null, Now);
        _order.Cancel(Now.AddHours(2), Now);
        _order.StatusAnswered(document.Id, Now.AddHours(2), null);

        _order.Deliver(Now.AddHours(1));

        document.NextStatus.ShouldBeNull();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_cancelled_orders_refused_document_asks_nobody_to_act(bool cancelledFirst)
    {
        SaleDocument document = Written();
        if (cancelledFirst)
            _order.Cancel(Now, Now);
        _order.Answered(document.Id, Refusal, Now);
        if (!cancelledFirst)
            _order.Cancel(Now, Now);

        document.State.ShouldBe(DocumentState.Closed);
        document.ClosedAt.ShouldBe(Now);
        document.NextStatus.ShouldBeNull();
    }

    [Fact]
    public void A_refused_document_is_closed_once()
    {
        SaleDocument document = Written();
        _order.Close(document.Id, Now).ShouldBeFalse("a document still to be sent is nobody's to close");
        _order.Answered(document.Id, Refusal, Now);

        _order.Close(document.Id, Now).ShouldBeTrue();
        _order.Close(document.Id, Now.AddHours(1)).ShouldBeTrue();

        document.ClosedAt.ShouldBe(Now);
        Should.Throw<DomainException>(() => _order.Resend(document.Id, 2, Names, Now));
        Should.Throw<DomainException>(() => _order.Answered(document.Id, null, Now));
    }

    [Fact]
    public void A_refused_status_leaves_its_document_taken_and_is_closed_without_settling_it_again()
    {
        SaleDocument document = Written();
        _order.Answered(document.Id, null, Now);
        _order.Deliver(Now);
        _order.StatusAnswered(document.Id, Now, Refusal);
        (document.State, document.RefusalReason).ShouldBe((DocumentState.Accepted, "other"));

        _order.Close(document.Id, Now).ShouldBeTrue();

        document.State.ShouldBe(DocumentState.Accepted);
        document.RefusalReason.ShouldBeNull();
        document.ClosedAt.ShouldBeNull();
    }

    private SaleDocument Written()
    {
        _order.Pack(Sale(Line(Milk, Shop, 1m)));
        Write((Shop, 1));

        return _order.Documents[0];
    }

    private void Write(params (Guid, long)[] numbers) => _order.Write(numbers, Names, Now);

    private static PackedSale Sale(params PackedLine[] lines) =>
        new(Now, "EUR", null, lines, [new SaleCharge("delivery", 5m, 1m, null)]);

    private static PackedLine Line(
        Guid product,
        Guid? location,
        decimal quantity,
        decimal price = 1m,
        decimal discount = 0m) =>
        new(product, location, "C62", quantity, price, discount, null, []);
}
