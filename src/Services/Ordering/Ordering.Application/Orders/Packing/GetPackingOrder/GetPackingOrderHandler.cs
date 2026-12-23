using System.Data;
using Common.Application;
using Dapper;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.Packing.GetPackingOrder;

/// <summary>§6.5's read of one order to pack, selecting no customer, address or contact (ADR-330).</summary>
public sealed class GetPackingOrderHandler(
    IDbConnectionFactory connections,
    ICurrentUser currentUser,
    TimeProvider clock,
    OrderFulfilmentOptions fulfilment)
    : IQueryHandler<GetPackingOrderQuery, PackingOrder?>
{
    // A null bound or amount is a row older than its column, read as the aggregate reads it (ADR-315, ADR-319).
    private const string Sql =
        $"""
        SELECT
            OrderId    = o.Id,
            PlacedAt   = o.PlacedAt,
            Currency   = o.Currency,
            HeldAmount = COALESCE(o.HeldAmount, o.AuthorisationAmount),
            Revision   = o.Revision,
            o.Substitution,
            o.PricesIncludeTax,
        {PackingClaimColumns.Select}
        FROM ordering.Orders o
        WHERE o.Id = @OrderId
            AND o.Status = N'Confirmed';

        SELECT
            LineId          = l.Id,
            ProductId       = l.ProductId,
            ProductName     = p.Name,
            Unit            = l.Unit,
            QuantityStep    = u.QuantityStep,
            OrderedQuantity = COALESCE(l.OrderedQuantity, l.Quantity),
            Quantity        = l.Quantity,
            UpperBound      = COALESCE(l.UpperBound, l.OrderedQuantity, l.Quantity),
            UnitPrice       = l.UnitPriceAmount,
            l.DiscountAmount,
            l.TaxAmount,
            l.ReplacesLineId,
            l.LocationId
        FROM ordering.OrderLines l
        LEFT JOIN ordering.ProductUnits u
            ON u.ProductId = l.ProductId
        LEFT JOIN ordering.Products p
            ON p.ProductId = l.ProductId
        WHERE l.OrderId = @OrderId
        ORDER BY l.Id;

        SELECT
            LineId = l.Id,
            b.Code,
            b.Quantity
        FROM ordering.OrderLines l
        CROSS APPLY OPENJSON(l.Batches)
            WITH (
                Code nvarchar(64) '$.Code',
                Quantity decimal(19, 3) '$.Quantity') b
        WHERE l.OrderId = @OrderId
        ORDER BY l.Id, b.Code;

        SELECT
            c.Amount,
            c.DiscountAmount,
            c.TaxAmount
        FROM ordering.OrderCharges c
        WHERE c.OrderId = @OrderId;

        SELECT TOP (1)
            ProposalId = a.Id,
            a.State,
            a.Total,
            a.ProposedAt,
            a.ExpiresAt,
            a.ClosedAt,
            a.SupplementAmount,
            a.PaymentExpiresAt,
            a.Lines
        FROM ordering.OrderAmendmentProposals a
        WHERE a.OrderId = @OrderId
        ORDER BY a.ProposedAt DESC, a.Id;
        """;

    // The column's names are AmendmentProposalConfiguration's.
    private const string ProposedLinesSql =
        """
        SELECT
            c.LineId,
            c.ProductId,
            ProductName    = p.Name,
            c.Unit,
            c.Quantity,
            ReplacesLineId = c.Replaces
        FROM OPENJSON(@Lines)
            WITH (
                LineId uniqueidentifier '$.LineId',
                ProductId uniqueidentifier '$.ProductId',
                Unit nvarchar(3) '$.Unit',
                Quantity decimal(19, 3) '$.Quantity',
                Replaces uniqueidentifier '$.Replaces') c
        LEFT JOIN ordering.Products p
            ON p.ProductId = c.ProductId
        ORDER BY c.LineId;
        """;

    public async Task<PackingOrder?> HandleAsync(GetPackingOrderQuery query, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();
        OrderRow? order;
        List<LineRow> lines;
        ILookup<Guid, PackingBatch> batches;
        List<ChargeRow> charges;
        ProposalRow? proposal;
        using (SqlMapper.GridReader results = await connection.QueryMultipleAsync(
            new CommandDefinition(
                Sql,
                new
                {
                    query.OrderId,
                    Caller = currentUser.TryGetId(out Guid caller) ? caller : (Guid?)null,
                    ClaimedAfter = clock.GetUtcNow() - fulfilment.ClaimTimeout
                },
                cancellationToken: ct)))
        {
            order = await results.ReadSingleOrDefaultAsync<OrderRow>();
            if (order is null)
                return null;

            lines = (await results.ReadAsync<LineRow>()).AsList();
            batches = (await results.ReadAsync<BatchRow>())
                .ToLookup(b => b.LineId, b => new PackingBatch(b.Code, b.Quantity));
            charges = (await results.ReadAsync<ChargeRow>()).AsList();
            proposal = await results.ReadSingleOrDefaultAsync<ProposalRow>();
        }

        IEnumerable<PackingProposalLine> proposed = proposal is null
            ? []
            : await connection.QueryAsync<PackingProposalLine>(
                new CommandDefinition(ProposedLinesSql, new { proposal.Lines }, cancellationToken: ct));

        // Summed here rather than in SQL, so each line is rounded as the aggregate rounds it (ADR-268).
        Money zero = Money.Zero(order.Currency);
        Money total = new OrderBreakdown(
                lines.Aggregate(zero, (sum, l) => sum + Money.Of(l.UnitPrice, order.Currency) * l.Quantity),
                Money.Of(lines.Sum(l => l.TaxAmount) + charges.Sum(c => c.TaxAmount), order.Currency),
                order.PricesIncludeTax,
                Money.Of(lines.Sum(l => l.DiscountAmount) + charges.Sum(c => c.DiscountAmount), order.Currency),
                Money.Of(charges.Sum(c => c.Amount), order.Currency))
            .Total();
        decimal held = order.HeldAmount
            ?? lines.Aggregate(zero, (sum, l) => sum + Money.Of(l.UnitPrice, order.Currency) * l.UpperBound).Amount;

        return new PackingOrder(
            order.OrderId,
            order.PlacedAt,
            order.Currency,
            Money.Of(held, order.Currency).Amount,
            total.Amount,
            order.Revision,
            order.ClaimedBy,
            order.ClaimedAt + fulfilment.ClaimTimeout,
            SubstitutionPolicies.ToCode(order.Substitution),
            [
                .. lines.Select(l => new PackingLine(
                    l.LineId,
                    l.ProductId,
                    l.ProductName,
                    l.Unit,
                    l.QuantityStep,
                    l.OrderedQuantity,
                    l.Quantity,
                    l.UpperBound,
                    l.ReplacesLineId,
                    l.LocationId,
                    [.. batches[l.LineId]]))
            ],
            proposal is null
                ? null
                : new PackingProposal(
                    proposal.ProposalId,
                    ProposalStates.ToCode(proposal.State),
                    Money.Of(proposal.Total, order.Currency).Amount,
                    proposal.ProposedAt,
                    proposal.ExpiresAt,
                    proposal.ClosedAt,
                    proposal.SupplementAmount is { } supplement ? Money.Of(supplement, order.Currency).Amount : null,
                    proposal.PaymentExpiresAt,
                    [.. proposed]));
    }

    private sealed record OrderRow
    {
        public Guid OrderId { get; init; }

        public DateTimeOffset PlacedAt { get; init; }

        public string Currency { get; init; } = null!;

        public decimal? HeldAmount { get; init; }

        public int Revision { get; init; }

        public SubstitutionPolicy Substitution { get; init; }

        public bool PricesIncludeTax { get; init; }

        public string? ClaimedBy { get; init; }

        public DateTimeOffset? ClaimedAt { get; init; }
    }

    private sealed record ProposalRow
    {
        public Guid ProposalId { get; init; }

        public ProposalState State { get; init; }

        public decimal Total { get; init; }

        public DateTimeOffset ProposedAt { get; init; }

        public DateTimeOffset ExpiresAt { get; init; }

        public DateTimeOffset? ClosedAt { get; init; }

        public decimal? SupplementAmount { get; init; }

        public DateTimeOffset? PaymentExpiresAt { get; init; }

        public string Lines { get; init; } = null!;
    }

    private sealed record LineRow
    {
        public Guid LineId { get; init; }

        public Guid ProductId { get; init; }

        public string? ProductName { get; init; }

        public string Unit { get; init; } = null!;

        public decimal? QuantityStep { get; init; }

        public decimal OrderedQuantity { get; init; }

        public decimal Quantity { get; init; }

        public decimal UpperBound { get; init; }

        public decimal UnitPrice { get; init; }

        public decimal DiscountAmount { get; init; }

        public decimal TaxAmount { get; init; }

        public Guid? ReplacesLineId { get; init; }

        public Guid? LocationId { get; init; }
    }

    private sealed record BatchRow
    {
        public Guid LineId { get; init; }

        public string Code { get; init; } = null!;

        public decimal Quantity { get; init; }
    }

    private sealed record ChargeRow
    {
        public decimal Amount { get; init; }

        public decimal DiscountAmount { get; init; }

        public decimal TaxAmount { get; init; }
    }
}
