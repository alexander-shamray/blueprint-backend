using Catalog.Domain.Categories;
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

    public const int MaxExternalIdLength = 64;

    public const int MaxBarcodes = 20;

    /// <summary>Ten years, past which a margin says the product is never sold.</summary>
    public const int MaxShelfLifeMarginDays = 3650;

    /// <summary>Ten years, past which a product keeping is not a figure a buyer weighs (ADR-295).</summary>
    public const int MaxShelfLifeDays = 3650;

    /// <summary>The widest a product's description may be in any locale, and so its columns' width.</summary>
    public const int MaxDescriptionLength = 4000;

    public const int MaxLocalisations = 20;

    public const int MaxBrandLength = 100;

    /// <summary>Room for a long ingredient list, short of the description's, which would crowd the page.</summary>
    public const int MaxCompositionLength = 2000;

    public const int MaxGalleryImages = 10;

    /// <summary>The listed products a seller may have at once, each held in every replica (ADR-392).</summary>
    public const int MaxListedPerSeller = 5000;

    /// <summary>The unpublished drafts a seller may have at once, withdrawn ones left out (ADR-405).</summary>
    public const int MaxDraftsPerSeller = 5000;

    private readonly List<ProductBarcode> _barcodes = [];

    private readonly List<ProductLocalisation> _localisations = [];

    private readonly List<GalleryImage> _gallery = [];

    /// <summary>The name a caller whose locale has no localisation reads, as <see cref="Description"/> is.</summary>
    public string Name { get; private set; }

    public string? Description { get; private set; }

    /// <summary>The product's name and description per locale, one each (ADR-284).</summary>
    public IReadOnlyCollection<ProductLocalisation> Localisations => _localisations;

    public string? ThumbnailUrl { get; private set; }

    /// <summary>The price of one <see cref="Unit"/>; a draft's is null until set, a published one's never.</summary>
    public Money? Price { get; private set; }

    /// <summary>A code <see cref="UnitsOfMeasure"/> lists, fixed at publication like the next two (ADR-268).</summary>
    public string Unit { get; private set; }

    /// <summary>An ordered quantity is a multiple of it.</summary>
    public decimal QuantityStep { get; private set; }

    /// <summary>How far above the ordered quantity the packed one may be, as a fraction from zero to one.</summary>
    public decimal QuantityTolerance { get; private set; }

    /// <summary>The <see cref="OpenCode"/> a deployment's tax table rates the product under; null for its default.
    /// </summary>
    public string? TaxCategory { get; private set; }

    public DateTimeOffset PublishedAt { get; private set; }

    /// <summary>A draft from <see cref="Draft"/> until <see cref="PublishDraft"/> (ADR-293).</summary>
    public ProductStatus Status { get; private set; }

    /// <summary>The source's suspension: the external system's, or the seller's for an unbound product.</summary>
    public bool SuspendedBySource { get; private set; }

    /// <summary>The operator's suspension, which only the operator's side lifts (ADR-291).</summary>
    public bool SuspendedByOperator { get; private set; }

    /// <summary>Off sale while published: either side's suspension holds it (ADR-291).</summary>
    public bool IsSuspended => SuspendedBySource || SuspendedByOperator;

    /// <summary>The stamp of the newest announced change of <see cref="IsSuspended"/>, ADR-090's to restage.</summary>
    public DateTimeOffset? SuspensionChangedAt { get; private set; }

    /// <summary>What an external system calls the product, set once and never changed (ADR-283).</summary>
    public string? ExternalId { get; private set; }

    /// <summary>The external system's name for the product, which no customer is shown.</summary>
    public string? AccountingName { get; private set; }

    /// <summary>At most one product of a seller that is not withdrawn holds a given one (ADR-283).</summary>
    public IReadOnlyCollection<ProductBarcode> Barcodes => _barcodes;

    /// <summary>The whole days before its expiry at which a batch of the product stops being sold.</summary>
    public int MinimumRemainingShelfLifeDays { get; private set; }

    /// <summary>The card's members below are the platform's own and ride no event (ADR-284, ADR-295).</summary>
    public string? Brand { get; private set; }

    /// <summary>What the product is made of, as text with line feeds, as <see cref="Description"/> is.</summary>
    public string? Composition { get; private set; }

    /// <summary>What one <see cref="Unit"/> holds, which the price per kilogram or litre is read from.</summary>
    public NetContent? NetContent { get; private set; }

    /// <summary>The whole days the product keeps from its making, as the card shows; not the sale margin.</summary>
    public int? ShelfLifeDays { get; private set; }

    /// <summary>The category the listing finds the product under, and under each of its ancestors (ADR-298).</summary>
    public CategoryId? Category { get; private set; }

    /// <summary>The page's images besides the thumbnail, in <see cref="GalleryImage.Position"/> order.</summary>
    public IReadOnlyCollection<GalleryImage> Gallery => _gallery;

    /// <summary>Whether an external system owns the members ADR-283 lists, which closes them to a hand edit.</summary>
    public bool IsBound => ExternalId is not null;

    /// <summary>Null for a product no person published: the seeder's, and every row older than the column.</summary>
    /// <remarks>No seller owns such a product, so ADR-074's ownership check refuses every caller on it.</remarks>
    public SellerId? Seller { get; private set; }

    /// <summary>Set once by <see cref="Withdraw"/> and never cleared: a withdrawal is final (ADR-074).</summary>
    public DateTimeOffset? WithdrawnAt { get; private set; }

    /// <summary>The stamp of the newest event this product announced; the next is stamped after it (ADR-075).</summary>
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
        Money? price,
        ProductStatus status,
        DateTimeOffset publishedAt,
        SellerId? seller,
        string unit,
        decimal quantityStep,
        decimal quantityTolerance,
        string? accountingName,
        int minimumRemainingShelfLifeDays,
        string? description,
        string? taxCategory)
    {
        Id = id;
        Name = name;
        Description = description;
        ThumbnailUrl = thumbnailUrl;
        Price = price;
        Status = status;
        PublishedAt = publishedAt;
        LastEventAt = publishedAt;
        Seller = seller;
        Unit = unit;
        QuantityStep = quantityStep;
        QuantityTolerance = quantityTolerance;
        AccountingName = accountingName;
        MinimumRemainingShelfLifeDays = minimumRemainingShelfLifeDays;
        TaxCategory = taxCategory;
    }

    public static Product Publish(
        string name,
        string? thumbnailUrl,
        Money price,
        DateTimeOffset now,
        SellerId? seller = null,
        string unit = UnitsOfMeasure.Piece,
        decimal quantityStep = DefaultQuantityStep,
        decimal quantityTolerance = DefaultQuantityTolerance,
        IReadOnlyCollection<string>? barcodes = null,
        string? accountingName = null,
        int minimumRemainingShelfLifeDays = 0,
        string? description = null,
        IReadOnlyCollection<ProductLocalisation>? localisations = null,
        string? taxCategory = null)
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
        GuardShelfLifeMargin(minimumRemainingShelfLifeDays);
        if (description is { Length: > MaxDescriptionLength })
            throw new DomainException("A product's description is too long.");
        localisations ??= [];
        GuardLocalisations(localisations);
        if (taxCategory is not null)
            GuardTaxCategory(taxCategory);

        var product = new Product(
            ProductId.New(),
            name,
            thumbnailUrl,
            price,
            ProductStatus.Published,
            now,
            seller,
            unit,
            quantityStep,
            quantityTolerance,
            accountingName,
            minimumRemainingShelfLifeDays,
            description,
            taxCategory);
        product.ReplaceBarcodes(barcodes ?? []);
        product._localisations.AddRange(localisations);

        // Raised whether or not anything dispatches it (§5.5); §9.3's allow-list stages it on the Broker lane.
        product.Raise(product.Publication(now));

        return product;
    }

    /// <summary>A draft of the seller's, in the platform's units, which raises nothing until it is published.</summary>
    /// <remarks>Its <see cref="PublishedAt"/> is when it was drafted, the seller's list order, until then.</remarks>
    public static Product Draft(string name, Money? price, DateTimeOffset now, SellerId seller)
    {
        // Bug guards, as Publish's (§5.7). A seller is required, since no caller could publish a draft with none.
        if (string.IsNullOrWhiteSpace(name))
            throw new DomainException("A product must have a name.");
        if (price == default(Money))
            throw new DomainException("A product's price must be a price or none.");

        return new Product(
            ProductId.New(),
            name,
            null,
            price,
            ProductStatus.Draft,
            now,
            seller,
            UnitsOfMeasure.Piece,
            DefaultQuantityStep,
            DefaultQuantityTolerance,
            null,
            0,
            null,
            null);
    }

    /// <summary>Publishes a draft that has a price, raising what <see cref="Publish"/> raises (ADR-293).</summary>
    public void PublishDraft(DateTimeOffset now)
    {
        // Bug guards: the handler refuses each first, as a rule failure (§5.7).
        if (Status != ProductStatus.Draft)
            throw new DomainException("The product is already published.");
        if (WithdrawnAt is not null)
            throw new DomainException("A withdrawn product cannot be published.");
        if (Price is null)
            throw new DomainException("A product must have a price to be published.");

        Status = ProductStatus.Published;
        PublishedAt = NextStamp(now);
        Raise(Publication(PublishedAt));

        // Its source may have suspended the draft, which nobody was told while it was one (ADR-362).
        if (IsSuspended)
            AnnounceSuspension(now);
    }

    /// <summary>Names the category the product is taxed in; a published product's is named once (ADR-340).</summary>
    /// <remarks>
    /// A published product announces its publication again, as it stands now and stamped as its next event, so a
    /// subscriber orders it among the others (ADR-075) and one with no category takes this one.
    /// </remarks>
    public void SetTaxCategory(string taxCategory, DateTimeOffset now)
    {
        // Bug guards: the validator and the handler refuse each first (§5.7).
        if (WithdrawnAt is not null)
            throw new DomainException("A withdrawn product's tax category cannot change.");
        GuardTaxCategory(taxCategory);

        if (taxCategory == TaxCategory)
            return;
        if (Status == ProductStatus.Published && TaxCategory is not null)
            throw new DomainException("A published product's tax category cannot change once named.");

        TaxCategory = taxCategory;
        if (Status == ProductStatus.Published)
            Raise(Publication(NextStamp(now)));
    }

    /// <summary>Reprices the product in its own currency; the same price again raises nothing (§5.4).</summary>
    /// <remarks>
    /// A published product's currency is fixed, since Ordering keys a price by currency and a change would leave
    /// the old row orderable (§6.6); a draft's is not, and its change raises nothing, no consumer knowing it (ADR-293).
    /// </remarks>
    public void ChangePrice(Money price, DateTimeOffset now)
    {
        // Bug guards: the validator and the handler refuse all three first (§5.7).
        if (price == default)
            throw new DomainException("A product must have a price.");
        if (Status == ProductStatus.Published && price.Currency != Price!.Value.Currency)
            throw new DomainException("A product's price cannot change currency.");
        // A PriceChanged after the withdrawal would re-list the product in Ordering's projection (§6.6).
        if (WithdrawnAt is not null)
            throw new DomainException("A withdrawn product's price cannot change.");

        if (price == Price)
            return;

        Price = price;
        if (Status == ProductStatus.Published)
            Raise(new PriceChangedDomainEvent(Id, price, NextStamp(now)));
    }

    /// <summary>Sets or lifts one side's suspension, announcing a change of <see cref="IsSuspended"/> once.</summary>
    /// <remarks>
    /// Neither side's call touches the other's flag, so neither lifts the other's (ADR-291). A draft takes its source's
    /// flag and raises nothing, its publication announcing it (ADR-362).
    /// </remarks>
    public void SetSuspended(SuspensionSide side, bool suspended, DateTimeOffset now)
    {
        // Bug guards: the handler refuses both first, as rule failures (§5.7).
        if (WithdrawnAt is not null)
            throw new DomainException("A withdrawn product cannot be suspended or resumed.");
        if (Status != ProductStatus.Published && side != SuspensionSide.Source)
            throw new DomainException("Only a published product can be suspended or resumed by its operator.");

        bool wasSuspended = IsSuspended;
        if (side == SuspensionSide.Source)
            SuspendedBySource = suspended;
        else
            SuspendedByOperator = suspended;

        if (IsSuspended != wasSuspended && Status == ProductStatus.Published)
            AnnounceSuspension(now);
    }

    /// <summary>Sets the unit a draft will be sold in; a published product's is fixed (ADR-268).</summary>
    public void MeasureIn(string unit)
    {
        // Bug guards: the handler refuses each first (§5.7).
        if (WithdrawnAt is not null)
            throw new DomainException("A withdrawn product's unit cannot change.");
        if (Status != ProductStatus.Draft)
            throw new DomainException("A published product's unit cannot change.");
        if (UnitsOfMeasure.DecimalPlacesOf(unit) is not { } places)
            throw new DomainException("A product's unit must be one the platform lists.");
        if (!IsWithin(QuantityStep, places))
            throw new DomainException("A product's quantity step must be within its unit's precision.");

        Unit = unit;
    }

    private void AnnounceSuspension(DateTimeOffset now)
    {
        SuspensionChangedAt = NextStamp(now);
        Raise(
            IsSuspended
                ? new ProductSuspendedDomainEvent(Id, SuspensionChangedAt.Value)
                : (IDomainEvent)new ProductResumedDomainEvent(Id, SuspensionChangedAt.Value));
    }

    /// <summary>Sets what an external system knows the product by, each member whole (ADR-283).</summary>
    /// <remarks>
    /// Whether the caller may is the handler's to judge, since a bound product's source edits it too. The event
    /// carries what other contexts read, so a change of the accounting name alone raises none (§5.5).
    /// </remarks>
    public void Identify(
        string? externalId,
        string? accountingName,
        IReadOnlyCollection<string> barcodes,
        DateTimeOffset now)
    {
        // Bug guards: the validator and the handler refuse each first (§5.7).
        if (WithdrawnAt is not null)
            throw new DomainException("A withdrawn product's identifiers cannot change.");
        if (externalId is { Length: 0 or > MaxExternalIdLength })
            throw new DomainException("A product's external identifier is empty or too long.");
        if (ExternalId is not null && externalId != ExternalId)
            throw new DomainException("A product's external identifier cannot change once set.");

        bool changed = externalId != ExternalId;
        ExternalId = externalId;
        AccountingName = accountingName;
        changed |= ReplaceBarcodes(barcodes);

        // A draft's publication carries both, so its change has no one to tell (ADR-293).
        if (changed && Status == ProductStatus.Published)
            Raise(new ProductIdentifiersChangedDomainEvent(Id, externalId, BarcodeValues(), NextStamp(now)));
    }

    /// <summary>Sets the margin before expiry; nothing outside Catalog reads it yet, so it raises nothing.</summary>
    public void SetMinimumRemainingShelfLife(int days)
    {
        // Bug guards, as above (§5.7).
        if (WithdrawnAt is not null)
            throw new DomainException("A withdrawn product's shelf life margin cannot change.");
        GuardShelfLifeMargin(days);
        GuardMarginWithinShelfLife(days, ShelfLifeDays);

        MinimumRemainingShelfLifeDays = days;
    }

    /// <summary>Sets the card's attributes, each member whole, so null clears one (ADR-295).</summary>
    /// <remarks>
    /// A published product's change raises an event its page's cache drops the row on; a draft's raises none, since
    /// no public read shows a draft (ADR-292).
    /// </remarks>
    public void SetAttributes(
        string? brand,
        string? composition,
        NetContent? netContent,
        int? shelfLifeDays,
        DateTimeOffset now)
    {
        // Bug guards: the validator and the handler refuse each first (§5.7).
        if (WithdrawnAt is not null)
            throw new DomainException("A withdrawn product's attributes cannot change.");
        if (brand is { Length: 0 or > MaxBrandLength })
            throw new DomainException("A product's brand is empty or too long.");
        if (composition is { Length: 0 or > MaxCompositionLength })
            throw new DomainException("A product's composition is empty or too long.");
        if (netContent is { Unit: null })
            throw new DomainException("A product's net content must be one NetContent.Of built.");
        if (shelfLifeDays is < 1 or > MaxShelfLifeDays)
            throw new DomainException("A product's shelf life must be whole days within its bound.");
        GuardMarginWithinShelfLife(MinimumRemainingShelfLifeDays, shelfLifeDays);

        if (brand == Brand && composition == Composition && netContent == NetContent && shelfLifeDays == ShelfLifeDays)
            return;

        Brand = brand;
        Composition = composition;
        NetContent = netContent;
        ShelfLifeDays = shelfLifeDays;
        if (Status == ProductStatus.Published)
            // The write's own clock: no consumer orders on a local event, and ADR-090 restages a price at the stamp.
            Raise(new ProductAttributesChangedDomainEvent(Id, now));
    }

    /// <summary>Places the product in a category, or in none where it is null (ADR-298).</summary>
    /// <remarks>Whether the category exists is the handler's to judge: the aggregate holds no other (§5.6).</remarks>
    public void Categorise(CategoryId? category, DateTimeOffset now)
    {
        // Bug guard: the handler refuses it first (§5.7).
        if (WithdrawnAt is not null)
            throw new DomainException("A withdrawn product's category cannot change.");

        if (category == Category)
            return;

        Category = category;
        if (Status == ProductStatus.Published)
            // The write's own clock, as the attributes' event has, for the same reason (ADR-295).
            Raise(new ProductCategorisedDomainEvent(Id, now));
    }

    /// <summary>Sets the name, description and localisations, each whole; a held locale keeps its row.</summary>
    /// <remarks>
    /// On a published product a change of any name raises what subscribers store, and any change the cache's event;
    /// a draft raises neither, its publication carrying the names (ADR-304). A bound name is the seller's (ADR-283).
    /// </remarks>
    public void SetText(
        string name,
        string? description,
        IReadOnlyCollection<ProductLocalisation> localisations,
        DateTimeOffset now)
    {
        // Bug guards: the validator and the handler refuse each first (§5.7).
        if (WithdrawnAt is not null)
            throw new DomainException("A withdrawn product's text cannot change.");
        if (string.IsNullOrWhiteSpace(name))
            throw new DomainException("A product must have a name.");
        if (description is { Length: > MaxDescriptionLength })
            throw new DomainException("A product's description is too long.");
        GuardLocalisations(localisations);

        bool renamed = name != Name;
        Dictionary<string, string> namesBefore = NamesByLocale();
        bool changed = renamed || description != Description;
        Name = name;
        Description = description;

        changed |= _localisations.RemoveAll(held => !localisations.Any(l => IsLocaleOf(l, held))) > 0;
        foreach (ProductLocalisation given in localisations)
        {
            ProductLocalisation? held = _localisations.Find(l => IsLocaleOf(given, l));
            if (held is null)
            {
                _localisations.Add(given);
                changed = true;
            }
            else
            {
                changed |= held.Rewrite(given);
            }
        }

        if (!changed || Status != ProductStatus.Published)
            return;

        Dictionary<string, string> names = NamesByLocale();
        // Both in locale order, so equal sets compare equal pair by pair.
        if (renamed || !names.SequenceEqual(namesBefore))
            Raise(new ProductRenamedDomainEvent(Id, name, names, NextStamp(now)));

        // The write's own clock, as the attributes' event has, for the same reason (ADR-295).
        Raise(new ProductTextChangedDomainEvent(Id, now));
    }

    /// <summary>Sets the gallery whole, in the order given; an image whose key it holds keeps its row.</summary>
    /// <remarks>Whether each key is the caller's is the handler's to judge, as for the thumbnail (ADR-300).</remarks>
    public void SetGallery(IReadOnlyList<GalleryImage> images, DateTimeOffset now)
    {
        // Bug guards: the validator and the handler refuse each first (§5.7).
        if (WithdrawnAt is not null)
            throw new DomainException("A withdrawn product's gallery cannot change.");
        if (images.Count > MaxGalleryImages)
            throw new DomainException("A product's gallery has too many images.");
        if (images.DistinctBy(i => i.Key, StringComparer.Ordinal).Count() != images.Count)
            throw new DomainException("A product's gallery holds one image twice.");

        List<string> wanted = [.. images.Select(i => i.Key)];
        bool changed = _gallery.RemoveAll(held => !wanted.Contains(held.Key, StringComparer.Ordinal)) > 0;
        for (int position = 0; position < images.Count; position++)
        {
            GalleryImage? held = _gallery.Find(i => i.Key == images[position].Key);
            if (held is null)
            {
                held = images[position];
                _gallery.Add(held);
                changed = true;
            }

            changed |= held.MoveTo(position);
        }

        if (changed && Status == ProductStatus.Published)
            // The write's own clock, as the attributes' event has, for the same reason (ADR-295).
            Raise(new ProductGalleryChangedDomainEvent(Id, now));
    }

    /// <summary>Takes the product off sale for good; the listing hides it and new orders cannot price it.</summary>
    public void Withdraw(DateTimeOffset now)
    {
        // Bug guard: the handler refuses a second withdrawal first, as a rule failure (§5.7).
        if (WithdrawnAt is not null)
            throw new DomainException("The product is already withdrawn.");

        WithdrawnAt = NextStamp(now);
        foreach (ProductBarcode barcode in _barcodes)
            barcode.Release();

        // A draft was never announced, so its withdrawal is not either (ADR-293).
        if (Status == ProductStatus.Published)
            Raise(new ProductDiscontinuedDomainEvent(Id, WithdrawnAt.Value));
    }

    private ProductPublishedDomainEvent Publication(DateTimeOffset occurredAt) =>
        new(
            Id,
            Name,
            ThumbnailUrl,
            Price!.Value,
            Unit,
            QuantityStep,
            QuantityTolerance,
            TaxCategory,
            ExternalId,
            BarcodeValues(),
            NamesByLocale(),
            occurredAt);

    private static void GuardTaxCategory(string taxCategory)
    {
        if (!OpenCode.Is(taxCategory))
            throw new DomainException("A tax category is lower-case ASCII letters, digits and hyphens.");
    }

    private static void GuardShelfLifeMargin(int days)
    {
        if (days is < 0 or > MaxShelfLifeMarginDays)
            throw new DomainException("A product's shelf life margin must be whole days within its bound.");
    }

    private static void GuardLocalisations(IReadOnlyCollection<ProductLocalisation> localisations)
    {
        if (localisations.Count > MaxLocalisations)
            throw new DomainException("A product has too many localisations.");
        if (localisations.DistinctBy(l => l.Locale, StringComparer.OrdinalIgnoreCase).Count() != localisations.Count)
            throw new DomainException("A product has two localisations for one locale.");
    }

    // One locale has one row, whatever case a tag arrives in, as the guard above counts them.
    private static bool IsLocaleOf(ProductLocalisation given, ProductLocalisation held) =>
        string.Equals(given.Locale, held.Locale, StringComparison.OrdinalIgnoreCase);

    // Neither bounds the other where no shelf life is stated (ADR-299).
    private static void GuardMarginWithinShelfLife(int marginDays, int? shelfLifeDays)
    {
        if (shelfLifeDays is { } days && marginDays >= days)
            throw new DomainException("A product's sale margin must be shorter than its shelf life.");
    }

    // The rows that stay are kept, so a set that did not change writes nothing. True if the set changed.
    private bool ReplaceBarcodes(IReadOnlyCollection<string> barcodes)
    {
        HashSet<string> wanted = new(barcodes, StringComparer.Ordinal);
        if (wanted.Count > MaxBarcodes)
            throw new DomainException("A product has too many barcodes.");

        int removed = _barcodes.RemoveAll(b => !wanted.Contains(b.Value));
        wanted.ExceptWith(_barcodes.Select(b => b.Value));
        _barcodes.AddRange(wanted.Select(value => new ProductBarcode(value, Seller)));

        return removed > 0 || wanted.Count > 0;
    }

    private Dictionary<string, string> NamesByLocale() =>
        _localisations.OrderBy(l => l.Locale, StringComparer.Ordinal).ToDictionary(l => l.Locale, l => l.Name);

    private string[] BarcodeValues() => [.. _barcodes.Select(b => b.Value).Order(StringComparer.Ordinal)];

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
