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
            l.ReplacesLineId
        FROM ordering.OrderLines l
        LEFT JOIN ordering.ProductUnits u
            ON u.ProductId = l.ProductId
        LEFT JOIN ordering.Products p
            ON p.ProductId = l.ProductId
        WHERE l.OrderId = @OrderId
        ORDER BY l.Id;
        """;

    public async Task<PackingOrder?> HandleAsync(GetPackingOrderQuery query, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();
        using SqlMapper.GridReader results = await connection.QueryMultipleAsync(
            new CommandDefinition(
                Sql,
                new
                {
                    query.OrderId,
                    Caller = currentUser.TryGetId(out Guid caller) ? caller : (Guid?)null,
                    ClaimedAfter = clock.GetUtcNow() - fulfilment.ClaimTimeout
                },
                cancellationToken: ct));

        OrderRow? order = await results.ReadSingleOrDefaultAsync<OrderRow>();
        if (order is null)
            return null;

        List<LineRow> lines = (await results.ReadAsync<LineRow>()).AsList();

        // Summed here rather than in SQL, so each line is rounded as the aggregate rounds it (ADR-268).
        Money zero = Money.Zero(order.Currency);
        Money total = lines.Aggregate(zero, (sum, l) => sum + Money.Of(l.UnitPrice, order.Currency) * l.Quantity);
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
                    l.ReplacesLineId))
            ]);
    }

    private sealed record OrderRow
    {
        public Guid OrderId { get; init; }

        public DateTimeOffset PlacedAt { get; init; }

        public string Currency { get; init; } = null!;

        public decimal? HeldAmount { get; init; }

        public int Revision { get; init; }

        public SubstitutionPolicy Substitution { get; init; }

        public string? ClaimedBy { get; init; }

        public DateTimeOffset? ClaimedAt { get; init; }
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

        public Guid? ReplacesLineId { get; init; }
    }
}
