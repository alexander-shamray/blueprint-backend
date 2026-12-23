namespace Exchange.Domain.Sales;

/// <summary>An order as it was packed, kept until its documents are written (ADR-370).</summary>
/// <param name="PricesIncludeTax">Null from a publisher that did not say.</param>
public sealed record PackedSale(
    DateTimeOffset PackedAt,
    string Currency,
    bool? PricesIncludeTax,
    IReadOnlyList<PackedLine> Lines,
    IReadOnlyList<SaleCharge> Charges);

/// <param name="LocationId">Where the line was filled from, null on an order that did not know.</param>
public sealed record PackedLine(
    Guid ProductId,
    Guid? LocationId,
    string Unit,
    decimal Quantity,
    decimal UnitPrice,
    decimal Discount,
    SaleTax? Tax,
    IReadOnlyList<TakenBatch> Batches);

/// <summary>What the order cost beside its goods, one of a kind at most.</summary>
public sealed record SaleCharge(string Kind, decimal Amount, decimal Discount, SaleTax? Tax);

/// <param name="Amount">On what is taxed less its discount, and part of it where prices include tax.</param>
public sealed record SaleTax(string Category, decimal Rate, decimal Amount);

/// <param name="Code">As the packer scanned it.</param>
public sealed record TakenBatch(string Code, decimal Quantity);
