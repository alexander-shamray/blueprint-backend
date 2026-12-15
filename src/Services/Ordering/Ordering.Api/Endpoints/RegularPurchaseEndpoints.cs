using Common.Application;
using Common.Web;
using Ordering.Application.RegularPurchases.GetRegularPurchases;
using Ordering.Application.RegularPurchases.SetRegularPurchaseSettings;

namespace Ordering.Api.Endpoints;

/// <summary>What the caller buys regularly, at <c>/v1/orders/regular-purchases</c>, and their switch for it
/// (ADR-353).</summary>
/// <remarks>Behind <c>orders:write</c>, the read too, on the cart's argument (ADR-349).</remarks>
public static class RegularPurchaseEndpoints
{
    public static void MapRegularPurchaseEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app
            .MapGroup("/v1/orders/regular-purchases")
            .WithTags("Regular purchases")
            .RequireAuthorization(OrderingPermissions.Write);

        group
            .MapGet(
                "/",
                async (IDispatcher dispatcher, CancellationToken ct) =>
                    Results.Ok(await dispatcher.QueryAsync(new GetRegularPurchasesQuery(), ct)))
            .Produces<RegularPurchasesView>()
            .WithName("GetRegularPurchases");

        group
            .MapPut(
                "/settings",
                async (SetRegularPurchaseSettingsCommand command, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result changed = await dispatcher.SendAsync(command, ct);

                    return changed.IsSuccess
                        ? Results.Ok(await dispatcher.QueryAsync(new GetRegularPurchasesQuery(), ct))
                        : changed.ToHttpResult();
                })
            // Sets the switch whole, so a repeat finds it so.
            .RetrySafe(RetrySafety.Convergent)
            .WithRequestExample(new SetRegularPurchaseSettingsCommand(true))
            .Produces<RegularPurchasesView>()
            .WithName("SetRegularPurchaseSettings");
    }
}
