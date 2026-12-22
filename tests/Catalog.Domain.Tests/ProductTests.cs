using Catalog.Domain.Categories;
using Catalog.Domain.Common;
using Catalog.Domain.Products;
using Common.Domain;
using Shouldly;
using Xunit;

namespace Catalog.Domain.Tests;

/// <summary>
/// The first aggregate, tested §12.3's way: no dependencies, no doubles, the
/// clock a fixed parameter.
/// </summary>
public class ProductTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 8, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Publish_sets_every_member_from_its_arguments()
    {
        Money price = Money.Of(19.99m, "EUR");

        var product = Product.Publish("Walnut desk", "https://cdn.example/desk.jpg", price, Now);

        product.Id.Value.ShouldNotBe(Guid.Empty);
        product.Name.ShouldBe("Walnut desk");
        product.ThumbnailUrl.ShouldBe("https://cdn.example/desk.jpg");
        product.Price.ShouldBe(price);
        product.PublishedAt.ShouldBe(Now, "the clock is a parameter — the domain never reads it (§5.4)");
    }

    [Fact]
    public void Publish_raises_the_domain_event_with_the_full_contract_payload()
    {
        // Everything ProductPublished declares rides on the event (§5.5) — a
        // field missing here is one the integration-event mapper cannot carry.
        Money price = Money.Of(19.99m, "EUR");

        var product = Product.Publish("Walnut desk", "https://cdn.example/desk.jpg", price, Now);

        IDomainEvent raised = product.DomainEvents.ShouldHaveSingleItem();
        ProductPublishedDomainEvent published = raised.ShouldBeOfType<ProductPublishedDomainEvent>();
        published.ProductId.ShouldBe(product.Id);
        published.Name.ShouldBe("Walnut desk");
        published.ThumbnailUrl.ShouldBe("https://cdn.example/desk.jpg");
        published.Price.ShouldBe(price);
        published.OccurredAt.ShouldBe(Now);
    }

    [Fact]
    public void Publish_defaults_to_a_piece()
    {
        var product = Product.Publish("Walnut desk", null, Money.Of(19.99m, "EUR"), Now);

        product.Unit.ShouldBe("C62");
        product.QuantityStep.ShouldBe(1m);
        product.QuantityTolerance.ShouldBe(0m);
    }

    [Theory]
    [InlineData("KGM", 0.001, 0)]
    [InlineData("GRM", 50, 0.1)]
    [InlineData("MTR", 2.5, 1)]
    [InlineData("C62", 6, 0.1234)]
    public void Publish_carries_a_measured_products_unit_step_and_tolerance_onto_the_event(
        string unit,
        decimal step,
        decimal tolerance)
    {
        Product product = Measured(unit, step, tolerance);

        product.Unit.ShouldBe(unit);
        product.QuantityStep.ShouldBe(step);
        product.QuantityTolerance.ShouldBe(tolerance);

        ProductPublishedDomainEvent published = product.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBeOfType<ProductPublishedDomainEvent>();
        published.Unit.ShouldBe(unit);
        published.QuantityStep.ShouldBe(step);
        published.QuantityTolerance.ShouldBe(tolerance);
    }

    [Theory]
    [InlineData("LBR", 1, 0)]
    [InlineData("C62", 0, 0)]
    [InlineData("C62", -1, 0)]
    [InlineData("C62", 0.5, 0)]
    [InlineData("GRM", 0.5, 0)]
    [InlineData("KGM", 0.0005, 0)]
    [InlineData("KGM", 0.25, -0.1)]
    [InlineData("KGM", 0.25, 1.0001)]
    [InlineData("KGM", 0.25, 0.00001)]
    public void Publish_refuses_an_unlisted_unit_and_a_step_or_tolerance_out_of_bounds(
        string unit,
        decimal step,
        decimal tolerance)
    {
        Should.Throw<DomainException>(() => Measured(unit, step, tolerance));
    }

    private static Product Measured(string unit, decimal step, decimal tolerance) =>
        Product.Publish("Arabica beans", null, Money.Of(19.99m, "EUR"), Now, null, unit, step, tolerance);

    [Fact]
    public void Publish_accepts_a_product_without_a_thumbnail()
    {
        var product = Product.Publish("Walnut desk", null, Money.Of(19.99m, "EUR"), Now);

        product.ThumbnailUrl.ShouldBeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Publish_refuses_a_blank_name(string name)
    {
        // The bug guard, not input validation — the validator rejects this
        // before any handler runs, and reaching the throw means a caller
        // bypassed the always-valid boundary (§5.7).
        Should.Throw<DomainException>(() =>
            Product.Publish(name, null, Money.Of(19.99m, "EUR"), Now));
    }

    [Fact]
    public void Publish_refuses_a_default_price()
    {
        // The language keeps default(Money) constructible however private the
        // constructor is; the aggregate is where the null currency inside it
        // must stop, not the non-null column three layers later.
        Should.Throw<DomainException>(() =>
            Product.Publish("Walnut desk", null, default, Now));
    }

    [Fact]
    public void Each_publish_mints_its_own_identity()
    {
        var first = Product.Publish("Walnut desk", null, Money.Of(19.99m, "EUR"), Now);
        var second = Product.Publish("Walnut desk", null, Money.Of(19.99m, "EUR"), Now);

        first.Id.ShouldNotBe(second.Id, "identity comes from the factory, never from the caller's data");
    }

    [Fact]
    public void ChangePrice_reprices_and_raises_the_contract_payload()
    {
        var product = Product.Publish("Walnut desk", null, Money.Of(19.99m, "EUR"), Now);
        product.ClearDomainEvents();
        DateTimeOffset later = Now.AddHours(1);

        product.ChangePrice(Money.Of(24.50m, "EUR"), later);

        product.Price.ShouldBe(Money.Of(24.50m, "EUR"));
        PriceChangedDomainEvent changed = product.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBeOfType<PriceChangedDomainEvent>();
        changed.ProductId.ShouldBe(product.Id);
        changed.Price.ShouldBe(Money.Of(24.50m, "EUR"));
        changed.OccurredAt.ShouldBe(later);
    }

    [Fact]
    public void ChangePrice_to_the_same_price_raises_nothing()
    {
        // A change to the price the product already has is no change, so nothing is published for it.
        var product = Product.Publish("Walnut desk", null, Money.Of(19.99m, "EUR"), Now);
        product.ClearDomainEvents();

        product.ChangePrice(Money.Of(19.99m, "eur"), Now.AddHours(1));

        product.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void ChangePrice_refuses_another_currency()
    {
        // The handler refuses it first as a rule failure; reaching the guard is a bug (§5.7).
        var product = Product.Publish("Walnut desk", null, Money.Of(19.99m, "EUR"), Now);

        Should.Throw<DomainException>(() => product.ChangePrice(Money.Of(19.99m, "USD"), Now));
        product.Price.ShouldBe(Money.Of(19.99m, "EUR"));
    }

    [Fact]
    public void ChangePrice_refuses_a_default_price()
    {
        var product = Product.Publish("Walnut desk", null, Money.Of(19.99m, "EUR"), Now);

        Should.Throw<DomainException>(() => product.ChangePrice(default, Now));
    }

    [Fact]
    public void Publish_records_the_seller_it_is_given()
    {
        var seller = new SellerId(Guid.CreateVersion7());

        var product = Product.Publish("Walnut desk", null, Money.Of(19.99m, "EUR"), Now, seller);

        product.Seller.ShouldBe(seller);
        product.WithdrawnAt.ShouldBeNull();
    }

    [Fact]
    public void Withdraw_stamps_the_product_and_raises_the_contract_payload()
    {
        var product = Product.Publish("Walnut desk", null, Money.Of(19.99m, "EUR"), Now);
        product.ClearDomainEvents();
        DateTimeOffset later = Now.AddHours(1);

        product.Withdraw(later);

        product.WithdrawnAt.ShouldBe(later);
        ProductDiscontinuedDomainEvent discontinued = product.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBeOfType<ProductDiscontinuedDomainEvent>();
        discontinued.ProductId.ShouldBe(product.Id);
        discontinued.OccurredAt.ShouldBe(later);
    }

    [Fact]
    public void Withdraw_refuses_a_product_already_withdrawn()
    {
        // The handler refuses it first as a rule failure; reaching the guard is a bug (§5.7).
        var product = Product.Publish("Walnut desk", null, Money.Of(19.99m, "EUR"), Now);
        product.Withdraw(Now.AddHours(1));
        product.ClearDomainEvents();

        Should.Throw<DomainException>(() => product.Withdraw(Now.AddHours(2)));
        product.WithdrawnAt.ShouldBe(Now.AddHours(1));
        product.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void ChangePrice_refuses_a_withdrawn_product()
    {
        // A later PriceChanged would re-list the product in Ordering's projection (§6.6), so a withdrawal is final.
        var product = Product.Publish("Walnut desk", null, Money.Of(19.99m, "EUR"), Now);
        product.Withdraw(Now.AddHours(1));
        product.ClearDomainEvents();

        Should.Throw<DomainException>(() => product.ChangePrice(Money.Of(24.50m, "EUR"), Now.AddHours(2)));
        product.Price.ShouldBe(Money.Of(19.99m, "EUR"));
        product.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void Withdraw_on_a_clock_behind_the_last_price_stamps_after_that_price()
    {
        // The price committed first on a replica whose clock runs ahead; Ordering's projection keeps a
        // price row the withdrawal's stamp does not cover, so the stamp must follow the commits (ADR-075).
        var product = Product.Publish("Walnut desk", null, Money.Of(19.99m, "EUR"), Now);
        DateTimeOffset aheadClock = Now.AddMilliseconds(500);
        product.ChangePrice(Money.Of(24.50m, "EUR"), aheadClock);
        product.ClearDomainEvents();

        product.Withdraw(Now.AddMilliseconds(400));

        ProductDiscontinuedDomainEvent discontinued = product.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBeOfType<ProductDiscontinuedDomainEvent>();
        discontinued.OccurredAt.ShouldBe(aheadClock.AddTicks(1));
        product.WithdrawnAt.ShouldBe(discontinued.OccurredAt);
        product.LastEventAt.ShouldBe(discontinued.OccurredAt);
    }

    [Fact]
    public void ChangePrice_on_a_clock_behind_the_last_price_stamps_after_that_price()
    {
        // Two prices at one stamp leave delivery order to decide the amount, and in the stamps' wrong order the older
        // one wins (§6.6).
        var product = Product.Publish("Walnut desk", null, Money.Of(19.99m, "EUR"), Now);
        product.ChangePrice(Money.Of(24.50m, "EUR"), Now);
        product.ClearDomainEvents();

        product.ChangePrice(Money.Of(29.00m, "EUR"), Now.AddMilliseconds(-200));

        PriceChangedDomainEvent changed = product.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBeOfType<PriceChangedDomainEvent>();
        changed.OccurredAt.ShouldBe(Now.AddTicks(2));
        product.LastEventAt.ShouldBe(changed.OccurredAt);
    }

    [Fact]
    public void Publish_starts_the_products_stamps_at_its_publication()
    {
        var product = Product.Publish("Walnut desk", null, Money.Of(19.99m, "EUR"), Now);

        product.LastEventAt.ShouldBe(Now);
    }

    private static readonly SellerId Seller = new(Guid.CreateVersion7());

    private static Product Sold() => Product.Publish("Walnut desk", null, Money.Of(19.99m, "EUR"), Now, Seller);

    private static string[] Values(Product product) =>
        [.. product.Barcodes.Select(b => b.Value).Order(StringComparer.Ordinal)];

    [Fact]
    public void Publish_takes_barcodes_an_accounting_name_and_a_margin_and_leaves_the_product_unbound()
    {
        var product = Product.Publish(
            "Walnut desk",
            null,
            Money.Of(19.99m, "EUR"),
            Now,
            Seller,
            barcodes: ["2", "1", "2"],
            accountingName: "DESK WAL",
            minimumRemainingShelfLifeDays: 5);

        Values(product).ShouldBe(["1", "2"], "a set, whatever the caller repeats");
        product.Barcodes.ShouldAllBe(b => b.TakenFor == Seller);
        product.AccountingName.ShouldBe("DESK WAL");
        product.MinimumRemainingShelfLifeDays.ShouldBe(5);
        product.IsBound.ShouldBeFalse();
        product.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBeOfType<ProductPublishedDomainEvent>()
            .Barcodes.ShouldBe(["1", "2"]);
    }

    [Fact]
    public void Identify_binds_the_product_and_raises_both_members_whole()
    {
        Product product = Sold();
        product.Identify(null, null, ["1", "2"], Now);
        product.ClearDomainEvents();

        product.Identify("000-1742", "DESK WAL", ["2", "3"], Now);

        product.IsBound.ShouldBeTrue();
        product.ExternalId.ShouldBe("000-1742");
        product.AccountingName.ShouldBe("DESK WAL");
        Values(product).ShouldBe(["2", "3"]);

        ProductIdentifiersChangedDomainEvent raised = product.DomainEvents
            .ShouldHaveSingleItem()
            .ShouldBeOfType<ProductIdentifiersChangedDomainEvent>();
        raised.ProductId.ShouldBe(product.Id);
        raised.ExternalId.ShouldBe("000-1742");
        raised.Barcodes.ShouldBe(["2", "3"]);
        raised.OccurredAt.ShouldBe(product.LastEventAt);
        raised.OccurredAt.ShouldBeGreaterThan(Now, "a product's stamps follow its commits (ADR-075)");
    }

    [Fact]
    public void Identify_with_what_is_already_there_raises_nothing()
    {
        Product product = Sold();
        product.Identify("000-1742", null, ["1"], Now);
        product.ClearDomainEvents();
        DateTimeOffset stamp = product.LastEventAt;

        // The accounting name is Catalog's own, so its change is no event either.
        product.Identify("000-1742", "DESK WAL", ["1"], Now.AddDays(1));

        product.AccountingName.ShouldBe("DESK WAL");
        product.DomainEvents.ShouldBeEmpty();
        product.LastEventAt.ShouldBe(stamp);
    }

    [Theory]
    [InlineData("000-1743")]
    [InlineData(null)]
    public void Identify_refuses_to_change_or_clear_an_external_identifier(string? next)
    {
        Product product = Sold();
        product.Identify("000-1742", null, [], Now);

        Should.Throw<DomainException>(() => product.Identify(next, null, [], Now));

        product.ExternalId.ShouldBe("000-1742");
    }

    [Fact]
    public void Identify_refuses_a_value_out_of_bounds()
    {
        string[] tooMany = [.. Enumerable.Range(0, Product.MaxBarcodes + 1).Select(i => $"{i}")];

        Should.Throw<DomainException>(() => Sold().Identify("", null, [], Now));
        Should.Throw<DomainException>(() => Sold().Identify(new string('1', 65), null, [], Now));
        Should.Throw<DomainException>(() => Sold().Identify(null, null, [" "], Now));
        Should.Throw<DomainException>(() => Sold().Identify(null, null, [new string('1', 65)], Now));
        Should.Throw<DomainException>(() => Sold().Identify(null, null, tooMany, Now));
    }

    [Fact]
    public void Withdraw_keeps_the_barcodes_and_frees_them_for_another_product()
    {
        Product product = Sold();
        product.Identify("000-1742", null, ["1"], Now);

        product.Withdraw(Now);

        Values(product).ShouldBe(["1"]);
        product.Barcodes.ShouldAllBe(b => b.TakenFor == null);
        product.ExternalId.ShouldBe("000-1742");
    }

    [Fact]
    public void A_withdrawn_product_takes_no_identifiers_and_no_margin()
    {
        Product product = Sold();
        product.Withdraw(Now);

        Should.Throw<DomainException>(() => product.Identify("000-1742", null, [], Now));
        Should.Throw<DomainException>(() => product.SetMinimumRemainingShelfLife(1));
    }

    [Fact]
    public void The_shelf_life_margin_is_set_within_its_bound_and_raises_nothing()
    {
        Product product = Sold();
        product.ClearDomainEvents();

        product.SetMinimumRemainingShelfLife(Product.MaxShelfLifeMarginDays);

        product.MinimumRemainingShelfLifeDays.ShouldBe(Product.MaxShelfLifeMarginDays);
        product.DomainEvents.ShouldBeEmpty();
        Should.Throw<DomainException>(() => product.SetMinimumRemainingShelfLife(-1));
        Should.Throw<DomainException>(
            () => product.SetMinimumRemainingShelfLife(Product.MaxShelfLifeMarginDays + 1));
    }

    [Fact]
    public void Publish_carries_its_tax_category_onto_the_event_and_a_published_products_is_named_once()
    {
        var named = Product.Publish("Lamp", null, Money.Of(5m, "EUR"), Now, taxCategory: "reduced");
        named.TaxCategory.ShouldBe("reduced");
        named.DomainEvents.ShouldHaveSingleItem()
            .ShouldBeOfType<ProductPublishedDomainEvent>().TaxCategory.ShouldBe("reduced");
        named.ClearDomainEvents();

        named.SetTaxCategory("reduced", Now.AddDays(1));
        named.DomainEvents.ShouldBeEmpty("the same category again announces nothing");
        Should.Throw<DomainException>(() => named.SetTaxCategory("standard", Now.AddDays(1)));
        Should.Throw<DomainException>(
            () => Product.Publish("Lamp", null, Money.Of(5m, "EUR"), Now, taxCategory: "Reduced"));
    }

    [Fact]
    public void A_category_named_after_publication_announces_the_product_as_it_stands_at_its_next_stamp()
    {
        var product = Product.Publish("Lamp", null, Money.Of(5m, "EUR"), Now);
        product.ChangePrice(Money.Of(6m, "EUR"), Now.AddDays(1));
        product.Identify("000-1742", null, ["1"], Now.AddDays(2));
        DateTimeOffset stamped = product.LastEventAt;
        product.ClearDomainEvents();

        // A clock behind the last event's, as a skewed replica's is (ADR-075).
        product.SetTaxCategory("reduced", Now.AddDays(1));

        ProductPublishedDomainEvent again =
            product.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ProductPublishedDomainEvent>();
        again.TaxCategory.ShouldBe("reduced");
        again.OccurredAt.ShouldBe(stamped.AddTicks(1), "it is ordered after what it repeats");
        again.Price.ShouldBe(Money.Of(6m, "EUR"));
        again.ExternalId.ShouldBe("000-1742");
        again.Barcodes.ShouldBe(["1"]);
        product.LastEventAt.ShouldBe(again.OccurredAt);
        product.PublishedAt.ShouldBe(Now, "the seller's list order does not move");
    }

    [Fact]
    public void A_drafts_tax_category_moves_freely_and_rides_its_publication_and_a_withdrawn_products_is_refused()
    {
        var draft = Product.Draft("Lamp", Money.Of(5m, "EUR"), Now, new SellerId(Guid.CreateVersion7()));
        draft.SetTaxCategory("reduced", Now);
        draft.SetTaxCategory("standard", Now);
        draft.DomainEvents.ShouldBeEmpty("nobody knows a draft (ADR-293)");
        Should.Throw<DomainException>(() => draft.SetTaxCategory("no spaces", Now));

        draft.PublishDraft(Now.AddDays(1));
        draft.DomainEvents.ShouldHaveSingleItem()
            .ShouldBeOfType<ProductPublishedDomainEvent>().TaxCategory.ShouldBe("standard");

        draft.Withdraw(Now.AddDays(2));
        Should.Throw<DomainException>(() => draft.SetTaxCategory("standard", Now.AddDays(3)));
    }

    [Fact]
    public void A_margin_not_shorter_than_the_stated_shelf_life_is_a_bug_either_write_refuses()
    {
        Product marginFirst = Sold();
        marginFirst.SetMinimumRemainingShelfLife(30);
        Should.Throw<DomainException>(() => marginFirst.SetAttributes(null, null, null, 30, Now));
        marginFirst.SetAttributes(null, null, null, 31, Now);

        Product lifeFirst = Sold();
        lifeFirst.SetAttributes(null, null, null, 30, Now);
        Should.Throw<DomainException>(() => lifeFirst.SetMinimumRemainingShelfLife(30));
        lifeFirst.SetMinimumRemainingShelfLife(29);
    }

    [Fact]
    public void Publish_keeps_the_text_per_locale_and_the_event_carries_the_names_alone()
    {
        var product = Product.Publish(
            "Walnut desk",
            null,
            Money.Of(19.99m, "EUR"),
            Now,
            description: "Solid walnut.",
            localisations:
            [
                new ProductLocalisation("fr-FR", "Bureau en noyer", null),
                new ProductLocalisation("de-DE", "Schreibtisch aus Nussbaum", "Massives Nussbaumholz.")
            ]);

        product.Description.ShouldBe("Solid walnut.");
        product.Localisations.Select(l => (l.Locale, l.Name, l.Description)).ShouldBe(
        [
            ("fr-FR", "Bureau en noyer", null),
            ("de-DE", "Schreibtisch aus Nussbaum", "Massives Nussbaumholz.")
        ]);

        // A subscriber stores a name and no description, so the event carries only what it stores (ADR-284).
        ProductPublishedDomainEvent published =
            product.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ProductPublishedDomainEvent>();
        published.Names.ShouldBe(
            new Dictionary<string, string>
            {
                ["de-DE"] = "Schreibtisch aus Nussbaum",
                ["fr-FR"] = "Bureau en noyer"
            });
    }

    [Fact]
    public void Publish_without_localisations_has_none_and_an_empty_set_of_names()
    {
        var product = Product.Publish("Walnut desk", null, Money.Of(19.99m, "EUR"), Now);

        product.Description.ShouldBeNull();
        product.Localisations.ShouldBeEmpty();
        product.DomainEvents.OfType<ProductPublishedDomainEvent>().Single().Names.ShouldBeEmpty();
    }

    [Fact]
    public void Publish_refuses_a_locale_twice_too_many_localisations_and_a_description_too_long()
    {
        Money price = Money.Of(1m, "EUR");

        Should.Throw<DomainException>(() => Product.Publish(
            "Desk",
            null,
            price,
            Now,
            localisations: [new ProductLocalisation("de-DE", "A", null), new ProductLocalisation("de-de", "B", null)]));
        Should.Throw<DomainException>(() => Product.Publish(
            "Desk",
            null,
            price,
            Now,
            localisations:
            [
                .. Enumerable.Range(0, Product.MaxLocalisations + 1)
                    .Select(i => new ProductLocalisation($"x{i}", "A", null))
            ]));
        Should.Throw<DomainException>(() => Product.Publish(
            "Desk",
            null,
            price,
            Now,
            description: new string('x', Product.MaxDescriptionLength + 1)));
        Should.Throw<DomainException>(() => new ProductLocalisation("", "A", null));
        Should.Throw<DomainException>(() => new ProductLocalisation("de", " ", null));
        Should.Throw<DomainException>(
            () => new ProductLocalisation("de", "A", new string('x', Product.MaxDescriptionLength + 1)));
    }

    private static Product Drafted(Money? price = null) => Product.Draft("Walnut desk", price, Now, Seller);

    [Fact]
    public void A_draft_has_no_price_until_one_is_set_and_raises_nothing_on_the_way()
    {
        Product draft = Drafted();

        draft.Status.ShouldBe(ProductStatus.Draft);
        draft.Price.ShouldBeNull();
        draft.Seller.ShouldBe(Seller);

        // A draft's currency is not fixed yet, and none of its writes is announced (ADR-293).
        draft.ChangePrice(Money.Of(19.99m, "EUR"), Now.AddMinutes(1));
        draft.ChangePrice(Money.Of(21m, "USD"), Now.AddMinutes(2));
        draft.Identify("000-1742", "LAMP", ["4006381333931"], Now.AddMinutes(3));

        draft.Price.ShouldBe(Money.Of(21m, "USD"));
        draft.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void Publishing_a_draft_raises_ProductPublished_with_what_it_holds_then()
    {
        Product draft = Drafted(Money.Of(19.99m, "EUR"));
        draft.Identify("000-1742", null, ["4006381333931"], Now.AddMinutes(1));

        draft.PublishDraft(Now.AddMinutes(5));

        draft.Status.ShouldBe(ProductStatus.Published);
        draft.PublishedAt.ShouldBe(Now.AddMinutes(5));
        ProductPublishedDomainEvent published =
            draft.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ProductPublishedDomainEvent>();
        published.Price.ShouldBe(Money.Of(19.99m, "EUR"));
        published.Barcodes.ShouldBe(["4006381333931"]);
        published.ExternalId.ShouldBe("000-1742", "the draft's binding is announced by its publication");
        published.OccurredAt.ShouldBe(draft.PublishedAt);
        draft.LastEventAt.ShouldBe(draft.PublishedAt, "ADR-090 restages no PriceChanged for a fresh publication");
    }

    [Fact]
    public void A_draft_with_no_price_a_published_product_and_a_withdrawn_draft_cannot_be_published()
    {
        Should.Throw<DomainException>(() => Drafted().PublishDraft(Now));
        Should.Throw<DomainException>(() => Sold().PublishDraft(Now));

        Product withdrawn = Drafted(Money.Of(1m, "EUR"));
        withdrawn.Withdraw(Now);
        Should.Throw<DomainException>(() => withdrawn.PublishDraft(Now));
    }

    [Fact]
    public void A_withdrawn_draft_raises_nothing()
    {
        Product draft = Drafted();

        draft.Withdraw(Now.AddMinutes(1));

        draft.WithdrawnAt.ShouldNotBeNull();
        draft.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void A_draft_needs_a_name_and_a_whole_price_or_none()
    {
        Should.Throw<DomainException>(() => Product.Draft(" ", null, Now, Seller));
        Should.Throw<DomainException>(() => Product.Draft("Desk", default(Money), Now, Seller));
    }

    [Fact]
    public void Each_side_lifts_only_its_own_suspension_and_the_combined_answer_is_announced_once_per_change()
    {
        Product product = Sold();
        product.ClearDomainEvents();

        product.SetSuspended(SuspensionSide.Source, true, Now.AddMinutes(1));
        product.SetSuspended(SuspensionSide.Operator, true, Now.AddMinutes(2));
        product.SetSuspended(SuspensionSide.Source, false, Now.AddMinutes(3));

        // The operator's flag still holds it, so the source's lift changes nothing a consumer reads (ADR-291).
        product.IsSuspended.ShouldBeTrue();
        product.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ProductSuspendedDomainEvent>()
            .OccurredAt.ShouldBe(Now.AddMinutes(1));
        product.SuspensionChangedAt.ShouldBe(Now.AddMinutes(1));

        product.SetSuspended(SuspensionSide.Operator, false, Now.AddMinutes(4));

        product.IsSuspended.ShouldBeFalse();
        product.DomainEvents.Count.ShouldBe(2);
        product.DomainEvents[1].ShouldBeOfType<ProductResumedDomainEvent>().OccurredAt.ShouldBe(Now.AddMinutes(4));
        product.SuspensionChangedAt.ShouldBe(Now.AddMinutes(4));
    }

    [Fact]
    public void A_drafts_source_suspension_is_told_by_its_publication_and_only_while_it_holds()
    {
        Product held = Drafted(Money.Of(19.99m, "EUR"));
        held.SetSuspended(SuspensionSide.Source, true, Now.AddMinutes(1));
        held.DomainEvents.ShouldBeEmpty("nobody knows a draft (ADR-293)");
        held.SuspensionChangedAt.ShouldBeNull("ADR-090 restages a mark that was announced");

        held.PublishDraft(Now.AddMinutes(5));

        held.DomainEvents.Count.ShouldBe(2);
        held.DomainEvents[0].ShouldBeOfType<ProductPublishedDomainEvent>().OccurredAt.ShouldBe(Now.AddMinutes(5));
        held.DomainEvents[1].ShouldBeOfType<ProductSuspendedDomainEvent>().OccurredAt
            .ShouldBe(Now.AddMinutes(5).AddTicks(1), "ADR-075's order");
        held.SuspensionChangedAt.ShouldBe(Now.AddMinutes(5).AddTicks(1));

        Product lifted = Drafted(Money.Of(19.99m, "EUR"));
        lifted.SetSuspended(SuspensionSide.Source, true, Now);
        lifted.SetSuspended(SuspensionSide.Source, false, Now);
        lifted.PublishDraft(Now);
        lifted.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ProductPublishedDomainEvent>();
    }

    [Fact]
    public void A_drafts_unit_moves_among_the_listed_ones_and_is_fixed_at_publication()
    {
        Product draft = Drafted(Money.Of(19.99m, "EUR"));

        draft.MeasureIn("KGM");

        draft.Unit.ShouldBe("KGM");
        draft.DomainEvents.ShouldBeEmpty();
        Should.Throw<DomainException>(() => draft.MeasureIn("XXX"));
        draft.PublishDraft(Now);
        draft.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ProductPublishedDomainEvent>().Unit.ShouldBe("KGM");
        Should.Throw<DomainException>(() => draft.MeasureIn("GRM"));

        Product withdrawn = Drafted();
        withdrawn.Withdraw(Now);
        Should.Throw<DomainException>(() => withdrawn.MeasureIn("GRM"));
    }

    [Fact]
    public void A_suspension_stamps_after_the_products_last_event_on_a_clock_behind_it()
    {
        Product product = Sold();
        product.ChangePrice(Money.Of(24.50m, "EUR"), Now.AddMinutes(5));

        product.SetSuspended(SuspensionSide.Operator, true, Now.AddMinutes(1));

        product.SuspensionChangedAt.ShouldBe(Now.AddMinutes(5).AddTicks(1), "ADR-075's order of commits");
    }

    [Fact]
    public void A_draft_and_a_withdrawn_product_cannot_be_suspended()
    {
        Should.Throw<DomainException>(() => Drafted().SetSuspended(SuspensionSide.Operator, true, Now));

        Product withdrawn = Sold();
        withdrawn.Withdraw(Now);
        Should.Throw<DomainException>(() => withdrawn.SetSuspended(SuspensionSide.Source, true, Now));
    }

    [Fact]
    public void A_published_products_attributes_are_set_whole_and_raise_the_caches_event_once()
    {
        Product product = Sold();
        product.ClearDomainEvents();
        NetContent content = NetContent.Of(250m, NetContent.Gram);

        product.SetAttributes("Hollow Oak", "Walnut.\nBrass.", content, 365, Now.AddMinutes(1));
        product.SetAttributes("Hollow Oak", "Walnut.\nBrass.", content, 365, Now.AddMinutes(2));

        product.Brand.ShouldBe("Hollow Oak");
        product.Composition.ShouldBe("Walnut.\nBrass.");
        product.NetContent.ShouldBe(content);
        product.ShelfLifeDays.ShouldBe(365);
        product.DomainEvents.ShouldHaveSingleItem().ShouldBe(
            new ProductAttributesChangedDomainEvent(product.Id, Now.AddMinutes(1)),
            "the same set again changes nothing a cache holds");

        product.SetAttributes(null, null, null, null, Now.AddMinutes(3));

        product.Brand.ShouldBeNull();
        product.NetContent.ShouldBeNull();
        product.DomainEvents.Count.ShouldBe(2);
        product.LastEventAt.ShouldBe(Now, "a local event is not one ADR-075 orders");
    }

    [Fact]
    public void A_drafts_attributes_raise_nothing_and_a_withdrawn_products_are_refused()
    {
        Product draft = Drafted();

        draft.SetAttributes("Hollow Oak", null, null, 30, Now);

        draft.Brand.ShouldBe("Hollow Oak");
        draft.DomainEvents.ShouldBeEmpty();

        Product withdrawn = Sold();
        withdrawn.Withdraw(Now);
        Should.Throw<DomainException>(() => withdrawn.SetAttributes("Hollow Oak", null, null, null, Now));
    }

    [Theory]
    [InlineData("", null, null)]
    [InlineData(null, "", null)]
    [InlineData(null, null, 0)]
    [InlineData(null, null, Product.MaxShelfLifeDays + 1)]
    public void An_attribute_out_of_its_bound_is_a_bug_the_aggregate_refuses(
        string? brand,
        string? composition,
        int? days)
    {
        Should.Throw<DomainException>(() => Sold().SetAttributes(brand, composition, null, days, Now));
    }

    [Fact]
    public void A_default_net_content_or_a_long_brand_is_a_bug_the_aggregate_refuses()
    {
        Should.Throw<DomainException>(() => Sold().SetAttributes(null, null, default(NetContent), null, Now));
        Should.Throw<DomainException>(
            () => Sold().SetAttributes(new string('b', Product.MaxBrandLength + 1), null, null, null, Now));
    }

    [Fact]
    public void A_published_products_category_raises_the_caches_event_once_per_change()
    {
        Product product = Sold();
        product.ClearDomainEvents();
        CategoryId lamps = CategoryId.New();

        product.Categorise(lamps, Now.AddMinutes(1));
        product.Categorise(lamps, Now.AddMinutes(2));

        product.Category.ShouldBe(lamps);
        product.DomainEvents.ShouldHaveSingleItem().ShouldBe(
            new ProductCategorisedDomainEvent(product.Id, Now.AddMinutes(1)),
            "the same category again changes nothing a cache holds");

        product.Categorise(null, Now.AddMinutes(3));

        product.Category.ShouldBeNull();
        product.DomainEvents.Count.ShouldBe(2);
        product.LastEventAt.ShouldBe(Now, "a local event is not one ADR-075 orders");
    }

    [Fact]
    public void A_drafts_category_raises_nothing_and_a_withdrawn_products_is_refused()
    {
        Product draft = Drafted();
        CategoryId lamps = CategoryId.New();

        draft.Categorise(lamps, Now);

        draft.Category.ShouldBe(lamps);
        draft.DomainEvents.ShouldBeEmpty();

        Product withdrawn = Sold();
        withdrawn.Withdraw(Now);
        Should.Throw<DomainException>(() => withdrawn.Categorise(lamps, Now));
    }

    private static GalleryImage Image(string name) => new($"products/s/{name}.jpg", $"https://images.test/{name}.jpg");

    private static string[] Keys(Product product) =>
        [.. product.Gallery.OrderBy(i => i.Position).Select(i => i.Key)];

    [Fact]
    public void A_published_products_gallery_is_set_whole_in_order_and_raises_the_caches_event_once_per_change()
    {
        Product product = Sold();
        product.ClearDomainEvents();

        product.SetGallery([Image("a"), Image("b")], Now.AddMinutes(1));
        product.SetGallery([Image("a"), Image("b")], Now.AddMinutes(2));

        Keys(product).ShouldBe(["products/s/a.jpg", "products/s/b.jpg"]);
        product.DomainEvents.ShouldHaveSingleItem().ShouldBe(
            new ProductGalleryChangedDomainEvent(product.Id, Now.AddMinutes(1)),
            "the same gallery again changes nothing a cache holds");

        product.SetGallery([Image("b"), Image("a")], Now.AddMinutes(3));

        Keys(product).ShouldBe(["products/s/b.jpg", "products/s/a.jpg"], "a reorder is a change");
        product.DomainEvents.Count.ShouldBe(2);

        product.SetGallery([], Now.AddMinutes(4));

        product.Gallery.ShouldBeEmpty();
        product.DomainEvents.Count.ShouldBe(3);
        product.LastEventAt.ShouldBe(Now, "a local event is not one ADR-075 orders");
    }

    [Fact]
    public void An_image_the_gallery_holds_keeps_its_row_and_a_new_one_is_added()
    {
        Product product = Sold();
        product.SetGallery([Image("a")], Now);
        GalleryImage held = product.Gallery.Single();

        product.SetGallery([Image("c"), Image("a")], Now);

        product.Gallery.ShouldContain(held, "a held key is kept, not replaced, so its row is updated in place");
        held.Position.ShouldBe(1);
        Keys(product).ShouldBe(["products/s/c.jpg", "products/s/a.jpg"]);
    }

    [Fact]
    public void A_drafts_gallery_raises_nothing_and_a_withdrawn_products_is_refused()
    {
        Product draft = Drafted();

        draft.SetGallery([Image("a")], Now);

        draft.Gallery.ShouldHaveSingleItem();
        draft.DomainEvents.ShouldBeEmpty();

        Product withdrawn = Sold();
        withdrawn.Withdraw(Now);
        Should.Throw<DomainException>(() => withdrawn.SetGallery([Image("a")], Now));
    }

    [Fact]
    public void A_gallery_too_long_or_naming_an_image_twice_is_a_bug_the_aggregate_refuses()
    {
        GalleryImage[] tooMany = [.. Enumerable.Range(0, Product.MaxGalleryImages + 1).Select(i => Image($"{i}"))];

        Should.Throw<DomainException>(() => Sold().SetGallery(tooMany, Now));
        Should.Throw<DomainException>(() => Sold().SetGallery([Image("a"), Image("a")], Now));
        Should.Throw<DomainException>(() => new GalleryImage(" ", "https://images.test/a.jpg"));
        Should.Throw<DomainException>(() => new GalleryImage("products/s/a.jpg", ""));
    }

    private static ProductLocalisation German(string name, string? description = null) =>
        new("de-DE", name, description);

    [Fact]
    public void A_published_products_rename_carries_its_names_whole_at_the_next_stamp_and_drops_the_cache()
    {
        Product product = Sold();
        product.ClearDomainEvents();

        product.SetText("Walnut writing desk", "Oiled.", [German("Schreibtisch")], Now.AddMinutes(1));
        product.SetText("Walnut writing desk", "Oiled.", [German("Schreibtisch")], Now.AddMinutes(2));

        product.Name.ShouldBe("Walnut writing desk");
        product.Description.ShouldBe("Oiled.");
        product.Localisations.ShouldHaveSingleItem().Name.ShouldBe("Schreibtisch");
        product.DomainEvents.Count.ShouldBe(2, "the same text again changes nothing");
        ProductRenamedDomainEvent renamed = product.DomainEvents.OfType<ProductRenamedDomainEvent>().Single();
        renamed.Name.ShouldBe("Walnut writing desk");
        renamed.Names.ShouldBe(new Dictionary<string, string> { ["de-DE"] = "Schreibtisch" });
        renamed.OccurredAt.ShouldBe(Now.AddMinutes(1));
        product.LastEventAt.ShouldBe(Now.AddMinutes(1), "a rename is one of the events ADR-075 orders");
        product.DomainEvents.OfType<ProductTextChangedDomainEvent>().ShouldHaveSingleItem()
            .ShouldBe(new ProductTextChangedDomainEvent(product.Id, Now.AddMinutes(1)));
    }

    [Fact]
    public void A_localised_name_alone_is_a_rename_and_a_description_alone_is_not()
    {
        Product product = Sold();
        product.SetText("Walnut desk", null, [German("Schreibtisch")], Now);
        product.ClearDomainEvents();

        product.SetText("Walnut desk", null, [German("Schreibtisch", "Geölt.")], Now.AddMinutes(1));

        product.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ProductTextChangedDomainEvent>();
        product.Localisations.Single().Description.ShouldBe("Geölt.");

        product.ClearDomainEvents();
        product.SetText("Walnut desk", null, [], Now.AddMinutes(2));

        product.Localisations.ShouldBeEmpty();
        product.DomainEvents.OfType<ProductRenamedDomainEvent>().ShouldHaveSingleItem().Names.ShouldBeEmpty();
    }

    [Fact]
    public void A_held_locale_keeps_its_row_and_a_new_one_is_added()
    {
        Product product = Sold();
        product.SetText("Walnut desk", null, [German("Schreibtisch")], Now);
        ProductLocalisation held = product.Localisations.Single();

        product.SetText("Walnut desk", null, [new("fr-FR", "Bureau", null), German("Sekretär")], Now);

        product.Localisations.ShouldContain(held, "a held locale is rewritten, not replaced, so its row is updated");
        held.Name.ShouldBe("Sekretär");
        product.Localisations.Count.ShouldBe(2);
    }

    [Fact]
    public void A_drafts_text_raises_nothing_and_a_withdrawn_products_is_refused()
    {
        Product draft = Drafted();

        draft.SetText("Walnut writing desk", "Oiled.", [German("Schreibtisch")], Now);

        draft.Name.ShouldBe("Walnut writing desk");
        draft.DomainEvents.ShouldBeEmpty();

        Product withdrawn = Sold();
        withdrawn.Withdraw(Now);
        Should.Throw<DomainException>(() => withdrawn.SetText("Walnut desk", null, [], Now));
    }

    [Fact]
    public void A_text_out_of_its_bounds_is_a_bug_the_aggregate_refuses()
    {
        ProductLocalisation[] tooMany =
        [
            .. Enumerable.Range(0, Product.MaxLocalisations + 1)
                .Select(i => new ProductLocalisation($"l{i}", "N", null))
        ];

        Should.Throw<DomainException>(() => Sold().SetText(" ", null, [], Now));
        Should.Throw<DomainException>(
            () => Sold().SetText("Walnut desk", new string('d', Product.MaxDescriptionLength + 1), [], Now));
        Should.Throw<DomainException>(() => Sold().SetText("Walnut desk", null, tooMany, Now));
        Should.Throw<DomainException>(
            () => Sold().SetText("Walnut desk", null, [German("A"), new("de-de", "B", null)], Now));
    }
}
