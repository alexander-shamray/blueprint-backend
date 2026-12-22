using Common.Application;
using Common.Web;
using Ordering.Application.Orders.AmendOrder;
using Ordering.Application.Orders.CancelOrder;
using Ordering.Application.Orders.MarkOrderPacked;
using Ordering.Application.Orders.Packing.ClaimOrder;
using Ordering.Application.Orders.Packing.FindPackingProducts;
using Ordering.Application.Orders.Packing.GetPackingOrder;
using Ordering.Application.Orders.Packing.GetPackingQueue;
using Ordering.Application.Orders.Packing.ReleaseOrder;
using Ordering.Application.Orders.Packing.SetLineBatches;
using Ordering.Application.Orders.Packing.WithdrawProposal;

namespace Ordering.Api.Endpoints;

/// <summary>The packing workspace at <c>/v1/packing</c>: the queue, the claim and what a packer does under it
/// (ADR-330), and the product search (ADR-333).</summary>
/// <remarks>The permission is the group's, so a later route inherits it; the claim is each command's to check, and
/// the bound and the price are the order's (§11.4, ADR-319).</remarks>
public static class PackingEndpoints
{
    public static void MapPackingEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder packing = app
            .MapGroup("/v1/packing")
            .WithTags("Packing")
            .RequireAuthorization(OrderingPermissions.Fulfil);
        RouteGroupBuilder group = packing.MapGroup("/orders");

        packing
            .MapGet(
                "/products",
                async (string? query, string? cursor, int? limit, IDispatcher dispatcher, CancellationToken ct) =>
                    Results.Ok(
                        await dispatcher.QueryAsync(
                            new FindPackingProductsQuery(
                                query,
                                cursor,
                                limit ?? FindPackingProductsHandler.DefaultLimit),
                            ct)))
            .Produces<CursorPage<PackingProduct>>()
            .WithName("FindPackingProducts");

        group
            .MapGet(
                "/",
                async (string? cursor, int? limit, IDispatcher dispatcher, CancellationToken ct) =>
                    Results.Ok(
                        await dispatcher.QueryAsync(
                            new GetPackingQueueQuery(cursor, limit ?? GetPackingQueueHandler.DefaultLimit),
                            ct)))
            .Produces<CursorPage<PackingQueueOrder>>()
            .WithName("GetPackingQueue");

        // 404 for an order that does not exist and for one that is not waiting to be packed alike: neither is in the
        // workspace.
        group
            .MapGet(
                "/{id:guid}",
                async (Guid id, IDispatcher dispatcher, CancellationToken ct) =>
                    await dispatcher.QueryAsync(new GetPackingOrderQuery(id), ct) is { } order
                        ? Results.Ok(order)
                        : Results.Problem(statusCode: StatusCodes.Status404NotFound))
            .Produces<PackingOrder>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("GetPackingOrder");

        group
            .MapPost(
                "/{id:guid}/claim",
                async (Guid id, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result result = await dispatcher.SendAsync(new ClaimOrderCommand(id), ct);

                    return result.ToHttpResult();
                })
            // A claim the caller holds is kept, and runs on from the repeat (ADR-330).
            .RetrySafe(RetrySafety.Convergent)
            .WithName("ClaimOrder");

        group
            .MapDelete(
                "/{id:guid}/claim",
                async (Guid id, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result result = await dispatcher.SendAsync(new ReleaseOrderCommand(id), ct);

                    return result.ToHttpResult();
                })
            // Releasing an order nobody holds changes nothing.
            .RetrySafe(RetrySafety.Convergent)
            .WithName("ReleaseOrder");

        group
            .MapPost(
                "/{id:guid}/amendments",
                async (Guid id, AmendOrderRequest request, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result result = await dispatcher.SendAsync(
                        new AmendOrderCommand(
                            id,
                            request.AmendmentId,
                            request.Lines,
                            CommandOrigin.User,
                            request.Added),
                        ct);

                    return result.ToHttpResult();
                })
            // The order keeps every amendment id it applied or proposed and returns on one it holds (ADR-319).
            .RetrySafe(RetrySafety.Convergent)
            .WithRequestExample(
                new AmendOrderRequest(
                    Guid.Parse("0199b0c4-8b21-7c53-8e7f-4a6b8c9d0e1f"),
                    [new AmendedQuantity(Guid.Parse("0199b0c4-6f2e-7a31-8c5d-2e4f6a7b8c9d"), 1.26m)],
                    [
                        new AddedProduct(
                            Guid.Parse("0199b0c4-7d3c-7b42-9a1e-5c6d7e8f9a0b"),
                            1m,
                            Guid.Parse("0199b0c4-6f2e-7a31-8c5d-3f5a7b8c9d0e"))
                    ]))
            .WithName("AmendOrder");

        group
            .MapPut(
                "/{id:guid}/lines/{lineId:guid}/batches",
                async (
                    Guid id,
                    Guid lineId,
                    SetLineBatchesRequest request,
                    IDispatcher dispatcher,
                    CancellationToken ct) =>
                {
                    Result result = await dispatcher.SendAsync(
                        new SetLineBatchesCommand(id, lineId, request.Batches),
                        ct);

                    return result.ToHttpResult();
                })
            // It states the line's batches whole, so a repeat leaves them as the first did (ADR-359).
            .RetrySafe(RetrySafety.Convergent)
            .WithRequestExample(new SetLineBatchesRequest([new TakenBatch("L2412-07", 1.26m)]))
            .WithName("SetLineBatches");

        group
            .MapDelete(
                "/{id:guid}/proposals/{proposalId:guid}",
                async (Guid id, Guid proposalId, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result result = await dispatcher.SendAsync(new WithdrawProposalCommand(id, proposalId), ct);

                    return result.ToHttpResult();
                })
            // It names the proposal, so a repeat finds that one withdrawn and reaches no later one (ADR-335).
            .RetrySafe(RetrySafety.Convergent)
            .WithName("WithdrawProposal");

        group
            .MapPost(
                "/{id:guid}/packed",
                async (Guid id, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result result = await dispatcher.SendAsync(
                        new MarkOrderPackedCommand(id, CommandOrigin.User),
                        ct);

                    return result.ToHttpResult();
                })
            // Order.MarkPacked changes nothing on an order already packed (ADR-314).
            .RetrySafe(RetrySafety.Convergent)
            .WithName("MarkOrderPacked");
    }
}

/// <summary>The amendment's id, the quantities packed and the products put in that were not ordered; the order is
/// the route's, and the origin is not the caller's to state (§11.4).</summary>
public sealed record AmendOrderRequest(
    Guid AmendmentId,
    IReadOnlyList<AmendedQuantity> Lines,
    IReadOnlyList<AddedProduct>? Added = null);

/// <summary>Every batch the line was taken from; an empty list takes back what was said (ADR-359).</summary>
public sealed record SetLineBatchesRequest(IReadOnlyList<TakenBatch> Batches);
