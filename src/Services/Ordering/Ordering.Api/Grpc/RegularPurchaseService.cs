using System.Globalization;
using Common.Application;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Ordering.Application.RegularPurchases.GetRegularPurchases;
using Ordering.Purchases.V1;

namespace Ordering.Api.Grpc;

/// <summary>The caller's own regular purchases over gRPC, for the BFF's assistant (ADR-365).</summary>
/// <remarks>The query <c>RegularPurchaseEndpoints</c> dispatches, under the same permission; the subject is the
/// token's (§11.4).</remarks>
[Authorize(OrderingPermissions.Write)]
internal sealed class RegularPurchaseService(IDispatcher dispatcher) : RegularPurchases.RegularPurchasesBase
{
    public override async Task<GetRegularPurchasesReply> Get(
        GetRegularPurchasesRequest request,
        ServerCallContext context)
    {
        RegularPurchasesView view =
            await dispatcher.QueryAsync(new GetRegularPurchasesQuery(), context.CancellationToken);

        GetRegularPurchasesReply reply = new() { Recorded = view.Recorded };
        reply.Purchase.AddRange(view.Products.Select(Of));

        return reply;
    }

    private static RegularPurchase Of(RegularPurchaseView product)
    {
        RegularPurchase purchase = new()
        {
            ProductId = product.ProductId.ToString(),
            Unit = product.Unit,
            PurchaseDays = product.PurchaseDays,
            IntervalDays = product.IntervalDays.ToString(CultureInfo.InvariantCulture),
            LastBoughtAt = product.LastBoughtAt.ToTimestamp(),
            LastQuantity = product.LastQuantity.ToString(CultureInfo.InvariantCulture),
            RunsOutAt = product.RunsOutAt.ToTimestamp(),
            Supply = product.Supply
        };

        // proto3 has no null string; one left unset is absent.
        if (product.ProductName is not null)
            purchase.ProductName = product.ProductName;

        return purchase;
    }
}
