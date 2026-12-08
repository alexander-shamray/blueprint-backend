using Catalog.Domain.Common;
using Common.Domain;

namespace Catalog.Domain.Products;

/// <summary>Catalog's Product, a marketing object that must not share a class with Inventory's SKU (§3.1).</summary>
/// <remarks>The §5.4 shape; the clock is a parameter, because the domain never reads it (§5.7).</remarks>
public sealed class Product : AggregateRoot<ProductId>
{
    /// <summary>One: a whole unit at a time.</summary>
    public const decimal DefaultQuantityStep = 1m;

    /// <summary>None: what is packed is what was ordered.</summary>
    public const decimal DefaultQuantityTolerance = 0m;

    /// <summary>The finest a tolerance may be written, and so its column's scale.</summary>
    public const int ToleranceDecimalPlaces = 4;

    public string Name { get; private set; }

    public string? ThumbnailUrl { get; private set; }

    /// <summary>The price of one <see cref="Unit"/>.</summary>
    public Money Price { get; private set; }

    /// <summary>A code <see cref="UnitsOfMeasure"/> lists, fixed at publication like the next two (ADR-268).</summary>
    public string Unit { get; private set; }

    /// <summary>An ordered quantity is a multiple of it.</summary>
    public decimal QuantityStep { get; private set; }

    /// <summary>How far above the ordered quantity the packed one may be, as a fraction from zero to one.</summary>
    public decimal QuantityTolerance { get; private set; }

    public DateTimeOffset PublishedAt { get; private set; }

    /// <summary>Null for a product no person published: the seeder's, and every row older than the column.</summary>
    /// <remarks>No seller owns such a product, so ADR-074's ownership check refuses every caller on it.</remarks>
    public SellerId? Seller { get; private set; }

    /// <summary>Set once by <see cref="Withdraw"/> and never cleared: a withdrawal is final (ADR-074).</summary>
    public DateTimeOffset? WithdrawnAt { get; private set; }

    /// <summary>The stamp of the newest event this product raised; the next is stamped after it (ADR-075).</summary>
    public DateTimeOffset LastEventAt { get; private set; }

    // EF Core materialisation only; null-forgiving, so a defaulted member cannot hide a mapping hole.
    private Product()
    {
        Name = null!;
        Unit = null!;
    }

    private Product(
        ProductId id,
        string name,
        string? thumbnailUrl,
        Money price,
        DateTimeOffset publishedAt,
        SellerId? seller,
        string unit,
        decimal quantityStep,
        decimal quantityTolerance)
    {
        Id = id;
        Name = name;
        ThumbnailUrl = thumbnailUrl;
        Price = price;
        PublishedAt = publishedAt;
        LastEventAt = publishedAt;
        Seller = seller;
        Unit = unit;
        QuantityStep = quantityStep;
        QuantityTolerance = quantityTolerance;
    }

    public static Product Publish(
        string name,
        string? thumbnailUrl,
        Money price,
        DateTimeOffset now,
        SellerId? seller = null,
        string unit = UnitsOfMeasure.Piece,
        decimal quantityStep = DefaultQuantityStep,
        decimal quantityTolerance = DefaultQuantityTolerance)
    {
        // Bug guards, not input validation: the validator refuses each first (§5.7). The price check catches
        // default(Money), which Money's private constructor cannot prevent.
        if (string.IsNullOrWhiteSpace(name))
            throw new DomainException("A product must have a name.");
        if (price == default)
            throw new DomainException("A product must have a price.");
        if (UnitsOfMeasure.DecimalPlacesOf(unit) is not { } places)
            throw new DomainException("A product's unit must be one the platform lists.");
        if (quantityStep <= 0 || !IsWithin(quantityStep, places))
            throw new DomainException("A product's quantity step must be positive and within its unit's precision.");
        if (quantityTolerance is < 0 or > 1 || !IsWithin(quantityTolerance, ToleranceDecimalPlaces))
            throw new DomainException("A product's quantity tolerance must be a fraction from zero to one.");

        var product = new Product(
            ProductId.New(),
            name,
            thumbnailUrl,
            price,
            now,
            seller,
            unit,
            quantityStep,
            quantityTolerance);

        // Raised whether or not anything dispatches it (§5.5); §9.3's allow-list stages it on the Broker lane.
        product.Raise(
            new ProductPublishedDomainEvent(
                product.Id,
                name,
                thumbnailUrl,
                price,
                unit,
                quantityStep,
                quantityTolerance,
                now));

        return product;
    }

    /// <summary>Reprices the product in its own currency; the same price again raises nothing (§5.4).</summary>
    /// <remarks>
    /// The currency is fixed at publication, because Ordering's projection keys a price by currency and a change
    /// of currency would leave the old row orderable at the old amount (§6.6).
    /// </remarks>
    public void ChangePrice(Money price, DateTimeOffset now)
    {
        // Bug guards: the validator and the handler refuse all three first (§5.7).
        if (price == default)
            throw new DomainException("A product must have a price.");
        if (price.Currency != Price.Currency)
            throw new DomainException("A product's price cannot change currency.");
        // A PriceChanged after the withdrawal would re-list the product in Ordering's projection (§6.6).
        if (WithdrawnAt is not null)
            throw new DomainException("A withdrawn product's price cannot change.");

        if (price == Price)
            return;

        Price = price;
        Raise(new PriceChangedDomainEvent(Id, price, NextStamp(now)));
    }

    /// <summary>Takes the product off sale for good; the listing hides it and new orders cannot price it.</summary>
    public void Withdraw(DateTimeOffset now)
    {
        // Bug guard: the handler refuses a second withdrawal first, as a rule failure (§5.7).
        if (WithdrawnAt is not null)
            throw new DomainException("The product is already withdrawn.");

        WithdrawnAt = NextStamp(now);
        Raise(new ProductDiscontinuedDomainEvent(Id, WithdrawnAt.Value));
    }

    private static bool IsWithin(decimal value, int places) => decimal.Round(value, places) == value;

    /// <summary><paramref name="now"/>, or a tick after the last stamp where the clock has not passed it.</summary>
    /// <remarks>
    /// The row version serialises a product's commits, so stamps that follow them give Ordering's projection the
    /// commits' order, which one replica's skewed clock would otherwise invert (§6.6, ADR-075).
    /// </remarks>
    private DateTimeOffset NextStamp(DateTimeOffset now)
    {
        LastEventAt = now > LastEventAt ? now : LastEventAt.AddTicks(1);
        return LastEventAt;
    }
}
