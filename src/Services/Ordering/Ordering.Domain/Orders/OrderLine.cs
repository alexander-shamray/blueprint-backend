using Common.Domain;
using Ordering.Domain.Common;

namespace Ordering.Domain.Orders;

/// <summary>A line on an order: an entity reached only through <see cref="Order"/>, its invariants' owner.</summary>
/// <remarks>Its own key type, never <see cref="OrderId"/>, so a line cannot equal its order (§5.5).</remarks>
public sealed class OrderLine : Entity<OrderLineId>
{
    public ProductId ProductId { get; private set; }

    /// <summary>The product's unit as the price projection held it, a <c>UnitsOfMeasure</c> code (ADR-311).</summary>
    public string Unit { get; private set; } = null!;

    /// <summary>What the line holds now: <see cref="OrderedQuantity"/> until an amendment moves it (ADR-319).</summary>
    public decimal Quantity { get; private set; }
    public Money UnitPrice { get; private set; }

    /// <summary>The name the product had when the line was priced; null where none had reached Ordering.</summary>
    public string? ProductName { get; private set; }

    /// <summary>What was taken off the line as it was ordered, each with the code saying what it was (ADR-339).
    /// </summary>
    public IReadOnlyList<GrantedDiscount> Discounts { get; private set; } = [];

    private decimal _discountAmount;

    /// <summary>What is off <see cref="LineTotal"/> now.</summary>
    public Money DiscountAmount => Money.Of(_discountAmount, UnitPrice.Currency);

    private string? _taxCategory;

    private decimal _taxRate;

    /// <summary>Fixed when the line was priced, so a table changed since moves no order (ADR-337).</summary>
    public TaxRate Tax => TaxRate.Of(_taxCategory, _taxRate);

    private decimal _taxAmount;

    /// <summary>The tax on <see cref="LineTotal"/> less its discount, part of it or beside it as the order's prices
    /// say.</summary>
    public Money TaxAmount => Money.Of(_taxAmount, UnitPrice.Currency);

    // Null until the first amendment, which writes it: until then the line holds what was ordered (ADR-319).
    private decimal? _orderedQuantity;

    /// <summary>What the customer asked for, merged at placement and never moved by an amendment (ADR-319).</summary>
    public decimal OrderedQuantity => _orderedQuantity ?? Quantity;

    // Null on a line older than the column, placed when every tolerance was zero (ADR-311), so its bound is what
    // was ordered, which an amendment never moves (ADR-319).
    private decimal? _upperBound;

    /// <summary>The most this line may be packed as without asking the customer, fixed when it was placed or added
    /// (ADR-315, ADR-335).</summary>
    public decimal UpperBound => _upperBound ?? OrderedQuantity;

    /// <summary>Whether the customer has agreed to this much: up to the bound, or to what they accepted since.
    /// </summary>
    public bool Covers(decimal quantity) => quantity <= Math.Max(UpperBound, Quantity);

    /// <summary>The line this one was packed in place of; null for one that replaced none (ADR-334).
    /// </summary>
    public OrderLineId? Replaces { get; private set; }

    /// <summary>Where the line is filled from: what the order was placed with until Inventory answers, then where it
    /// is held (ADR-358).</summary>
    public LocationId? Location { get; private set; }

    /// <summary>Which batches the packer took it from, as far as they said (ADR-359).</summary>
    public IReadOnlyList<LineBatch> Batches { get; private set; } = [];

    public Money LineTotal => UnitPrice * Quantity;

    /// <summary>What the line costs at its <see cref="UpperBound"/>: its share of the amount to authorise.</summary>
    public Money UpperAmount => UnitPrice * UpperBound;

    // EF Core materialisation only (§5.4).
    private OrderLine() { }

    private OrderLine(
        OrderLineId id,
        ProductId productId,
        string unit,
        decimal quantity,
        Money unitPrice,
        string? productName,
        TaxRate? tax,
        LocationId? location)
    {
        Id = id;
        ProductId = productId;
        Unit = unit;
        Quantity = quantity;
        UnitPrice = unitPrice;
        ProductName = productName;
        _taxCategory = tax?.Category;
        _taxRate = tax?.Rate ?? 0m;
        Location = location;
    }

    /// <summary>Internal: only <see cref="Order"/> creates a line, its quantity guarded by <c>EnsureLine</c>.</summary>
    internal static OrderLine For(OrderItem item) =>
        new(
            OrderLineId.New(),
            item.Product,
            item.Unit,
            item.Quantity,
            item.UnitPrice,
            item.ProductName,
            item.Tax,
            item.Location);

    /// <summary>A line the customer did not order, so it was ordered at zero; what was packed is its bound
    /// (ADR-334).</summary>
    internal static OrderLine Added(ProposedLine line, Money unitPrice) =>
        new(
            line.LineId,
            line.ProductId,
            line.Unit,
            line.Quantity,
            unitPrice,
            line.ProductName,
            line.Tax,
            line.Location)
        {
            _orderedQuantity = 0m,
            _upperBound = line.Quantity,
            Replaces = line.Replaces
        };

    internal void IncreaseQuantity(decimal by)
    {
        if (by <= 0)
            throw new DomainException("Quantity must be positive.");

        Quantity += by;
    }

    /// <summary>Internal: only <see cref="Order"/> says where a line is filled from.</summary>
    internal void HoldAt(LocationId location)
    {
        // What was said of the batches is about the place the line leaves (ADR-359).
        if (Location != location)
            Batches = [];

        Location = location;
    }

    /// <summary>Internal: only <see cref="Order.SetBatches"/> says what a line was packed from.</summary>
    internal void TakeFrom(IReadOnlyList<LineBatch> batches)
    {
        if (batches.Any(b => string.IsNullOrWhiteSpace(b.Code) || b.Code.Length > LineBatch.MaxCodeLength))
            throw new DomainException($"A batch has a code of at most {LineBatch.MaxCodeLength} characters.");
        if (batches.DistinctBy(b => b.Code).Count() != batches.Count)
            throw new DomainException("A line names a batch once.");
        // Each before the sum, which overflows on quantities no line could hold.
        if (batches.Any(b => b.Quantity <= 0 || b.Quantity > Quantity) || batches.Sum(b => b.Quantity) > Quantity)
            throw new DomainException("Batches hold more than nothing each, and at most the line's quantity together.");
        if (UnitsOfMeasure.DecimalPlacesOf(Unit) is not { } places
            || batches.Any(b => decimal.Round(b.Quantity, places) != b.Quantity))
            throw new DomainException("A quantity has no more decimal places than its unit allows.");

        Batches = [.. batches];
    }

    /// <summary>Internal: <see cref="Order.Amend"/> owns the bound, the places and the amount held.</summary>
    internal void Amend(decimal quantity)
    {
        _orderedQuantity ??= Quantity;
        Quantity = quantity;
        // Which of them went back nobody said, so what is left is unknown until the packer says it again (ADR-359).
        if (Batches.Sum(b => b.Quantity) > quantity)
            Batches = [];
    }

    /// <summary>Takes more off the line as ordered, at most what is left of it.</summary>
    internal void Discount(string code, Money amount)
    {
        if (amount.Amount > LeftToDiscount.Amount)
            throw new DomainException("A discount is at most what it is taken off.");

        Discounts = [.. Discounts, new GrantedDiscount(code, amount.Amount)];
    }

    /// <summary>The line's discount at another <paramref name="amount"/>, in proportion to what was ordered.</summary>
    /// <remarks>From what was granted and never from the last rescaling, so amendments do not add their roundings up
    /// (ADR-339).</remarks>
    internal Money DiscountOn(Money amount) => DiscountOn(amount, UnitPrice);

    /// <summary>The same with the line at <paramref name="unitPrice"/>, which <paramref name="amount"/> is at.</summary>
    /// <remarks>At most what was ordered then costs; the grant itself stays, so a price that rises again finds it
    /// whole.</remarks>
    internal Money DiscountOn(Money amount, Money unitPrice)
    {
        Money ordered = unitPrice * OrderedQuantity;
        if (Discounts.Count == 0 || ordered.Amount == 0)
            return Money.Zero(UnitPrice.Currency);

        return ProRata.Of(Granted.Amount < ordered.Amount ? Granted : ordered, amount, ordered);
    }

    /// <summary>Recomputes the discount from what was granted, and <see cref="TaxAmount"/> on what is left at the rate
    /// the line keeps, once its quantity is settled.</summary>
    internal void Reprice(bool pricesIncludeTax)
    {
        Money discount = DiscountOn(LineTotal);
        _discountAmount = discount.Amount;
        _taxAmount = Tax.On(LineTotal - discount, pricesIncludeTax).Amount;
    }

    /// <summary>Internal: only <see cref="Order"/> gives an unpaid line another price.</summary>
    internal void Reprice(Money unitPrice, bool pricesIncludeTax)
    {
        UnitPrice = unitPrice;
        Reprice(pricesIncludeTax);
    }

    /// <summary>What was ordered less what has been granted: the most another discount may take.</summary>
    internal Money LeftToDiscount => OrderedAmount - Granted;

    private Money OrderedAmount => UnitPrice * OrderedQuantity;

    private Money Granted => Money.Of(Discounts.Sum(d => d.Amount), UnitPrice.Currency);

    /// <summary>Fixes the bound from the merged quantity at placement, so the line's later quantity cannot move it.
    /// </summary>
    internal void FixUpperBound(decimal tolerance)
    {
        if (tolerance is < 0m or > 1m)
            throw new DomainException("A quantity tolerance is a fraction from zero to one.");

        _upperBound = UnitsOfMeasure.UpperBound(Quantity, tolerance, Unit);
    }
}
