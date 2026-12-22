using System.Globalization;
using Common.Assistant.Tools;
using Grpc.Core;
using Ordering.Purchases.V1;
using static Web.Bff.Assistant.ToolAnswer;

namespace Web.Bff.Assistant;

/// <summary>What <c>list_regular_purchases</c> tells the model of Ordering's answer (ADR-365).</summary>
internal static class RegularPurchaseList
{
    /// <summary>The most products answered, what is running out first: enough for one reply.</summary>
    public const int MaxProducts = 25;

    private const string RunningOut = "running_out";

    private const string Stocked = "stocked";

    private const string Lapsed = "lapsed";

    public static async Task<ToolOutcome> AnswerAsync(
        RegularPurchases.RegularPurchasesClient ordering,
        CancellationToken ct)
    {
        GetRegularPurchasesReply reply;

        try
        {
            reply = await ordering.GetAsync(new GetRegularPurchasesRequest(), cancellationToken: ct);
        }
        catch (RpcException e) when (e.StatusCode == StatusCode.Unauthenticated)
        {
            // The token outlived; the customer's next message starts a turn under a fresh one.
            return Refused("sign_in_expired");
        }

        Product?[] products = [.. reply.Purchase.Select(Of)];

        // §9.7's rule 6: a reply that breaks regular_purchases.proto is Ordering's fault, not an answer.
        if (products.Contains(null) || (!reply.Recorded && products.Length > 0))
            return Refused("ordering_unavailable");

        // Stable, so the soonest to run out stays first within each.
        Product[] shown =
        [
            .. products
                .Select(p => p!)
                .OrderBy(p => p.Supply switch { RunningOut => 0, Stocked => 1, _ => 2 })
                .Take(MaxProducts)
        ];

        return Found(new { reply.Recorded, Products = shown, LeftOut = products.Length - shown.Length });
    }

    private static Product? Of(RegularPurchase purchase) =>
        Guid.TryParse(purchase.ProductId, out Guid product) &&
        Number(purchase.IntervalDays, out decimal interval) &&
        Number(purchase.LastQuantity, out decimal quantity) &&
        purchase is { LastBoughtAt: not null, RunsOutAt: not null, Supply: RunningOut or Stocked or Lapsed }
            ? new Product(
                product,
                purchase.HasProductName ? purchase.ProductName : null,
                purchase.Unit,
                purchase.PurchaseDays,
                interval,
                purchase.LastBoughtAt.ToDateTimeOffset(),
                quantity,
                purchase.RunsOutAt.ToDateTimeOffset(),
                purchase.Supply)
            : null;

    private static bool Number(string text, out decimal value) =>
        decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);

    private sealed record Product(
        Guid ProductId,
        string? ProductName,
        string Unit,
        int PurchaseDays,
        decimal IntervalDays,
        DateTimeOffset LastBoughtAt,
        decimal LastQuantity,
        DateTimeOffset RunsOutAt,
        string Supply);
}
