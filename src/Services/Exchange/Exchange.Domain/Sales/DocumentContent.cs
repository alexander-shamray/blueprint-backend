using Common.Domain;

namespace Exchange.Domain.Sales;

/// <summary>What one document says, fixed once written: a number sent again has to say the same (ADR-367).</summary>
/// <param name="PricesIncludeTax">Null where nothing here is taxed.</param>
public sealed record DocumentContent(
    DateTimeOffset PackedAt,
    string Currency,
    bool? PricesIncludeTax,
    decimal Total,
    IReadOnlyList<DocumentLine> Lines,
    IReadOnlyList<SaleCharge> Charges)
{
    /// <summary>Whether the source has an identifier for every product here.</summary>
    public bool Named => Lines.All(line => line.ExternalId is not null);

    /// <param name="externalIds">The source's identifier of each product that has one.</param>
    /// <param name="withCharges">On one of an order's documents and no other (ADR-367).</param>
    internal static DocumentContent Of(
        PackedSale sale,
        IEnumerable<PackedLine> lines,
        IReadOnlyDictionary<Guid, string> externalIds,
        bool withCharges)
    {
        DocumentLine[] stated = [.. lines.Select(line => DocumentLine.Of(line, sale.Currency, externalIds))];
        IReadOnlyList<SaleCharge> charges = withCharges ? sale.Charges : [];
        SaleTax[] taxes =
        [
            .. stated.Select(line => line.Tax).Concat(charges.Select(charge => charge.Tax)).OfType<SaleTax>()
        ];

        decimal total = stated.Sum(line => line.Amount - line.Discount) +
            charges.Sum(charge => charge.Amount - charge.Discount);
        if (sale.PricesIncludeTax is false)
            total += taxes.Sum(tax => tax.Amount);

        return new DocumentContent(
            sale.PackedAt,
            sale.Currency,
            taxes.Length == 0 ? null : sale.PricesIncludeTax,
            total,
            stated,
            charges);
    }

    internal DocumentContent Renamed(IReadOnlyDictionary<Guid, string> externalIds) =>
        this with
        {
            Lines = [.. Lines.Select(line => line with { ExternalId = externalIds.GetValueOrDefault(line.ProductId) })]
        };
}

/// <param name="ExternalId">Null where the source has none for the product, which no document can then say.</param>
/// <param name="Amount">Before the discount.</param>
public sealed record DocumentLine(
    Guid ProductId,
    string? ExternalId,
    string Unit,
    decimal Quantity,
    decimal UnitPrice,
    decimal Amount,
    decimal Discount,
    SaleTax? Tax,
    IReadOnlyList<TakenBatch> Batches)
{
    internal static DocumentLine Of(
        PackedLine line,
        string currency,
        IReadOnlyDictionary<Guid, string> externalIds) =>
        new(
            line.ProductId,
            externalIds.GetValueOrDefault(line.ProductId),
            line.Unit,
            line.Quantity,
            line.UnitPrice,
            LineAmount.Of(line.UnitPrice, line.Quantity, currency),
            line.Discount,
            line.Tax,
            line.Batches);
}
