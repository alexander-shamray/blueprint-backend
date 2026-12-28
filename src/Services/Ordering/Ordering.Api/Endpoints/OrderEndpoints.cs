using Common.Application;
using Common.Web;
using Ordering.Application.Orders;
using Ordering.Application.Orders.AnswerPriceProposal;
using Ordering.Application.Orders.AnswerProposal;
using Ordering.Application.Orders.CancelOrder;
using Ordering.Application.Orders.GetOrders;
using Ordering.Application.Orders.GetSagaState;
using Ordering.Application.Orders.PlaceOrder;
using Ordering.Application.Orders.QuoteOrder;
using Ordering.Domain.Orders;

namespace Ordering.Api.Endpoints;

/// <summary>One static class per aggregate (ADR-015), at <c>/v1/orders</c>: the gateway strips <c>/api</c>.</summary>
/// <remarks>Nothing here is anonymous: §10.2's <c>ordering</c> route requires authentication.</remarks>
public static class OrderEndpoints
{
    private static readonly string CustomerReason =
        CancellationReasons.ToCode(CancellationReason.CustomerRequest);

    public static void MapOrderEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app
            .MapGroup("/v1/orders")
            .WithTags("Orders")
            // Fail closed at the group (§11.4): a later endpoint inherits authentication rather than arriving open.
            .RequireAuthorization();

        // Bound straight from the body: the command carries no CustomerId to bind (§11.4).
        group
            .MapPost(
                "/",
                async (PlaceOrderCommand command, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result<Guid> result = await dispatcher.SendAsync(command, ct);

                    return result.ToHttpResult();
                })
            .RequireAuthorization(OrderingPermissions.Write)
            .WithRequestExample(
                new PlaceOrderCommand(
                    Guid.Parse("0199b0c4-8b21-7c53-8e7f-4a6b8c9d0e1f"),
                    [new PlaceOrderItem(Guid.Parse("0199b0c4-6f2e-7a31-8c5d-2e4f6a7b8c9d"), 2)],
                    new AddressDto("1 Example Street", null, "Sampleton", "1234 AB", "NL", Apartment: "12", Floor: "3"),
                    "EUR"))
            .WithName("PlaceOrder");

        // Behind orders:write, as placing is: it prices what that caller is about to place (ADR-345).
        group
            .MapPost(
                "/quote",
                async (QuoteOrderQuery query, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result<OrderQuote> result = await dispatcher.QueryAsync(query, ct);

                    return result.ToHttpResult();
                })
            .RequireAuthorization(OrderingPermissions.Write)
            .RetrySafe(RetrySafety.ReadOnly)
            .WithRequestExample(
                new QuoteOrderQuery(
                    [new PlaceOrderItem(Guid.Parse("0199b0c4-6f2e-7a31-8c5d-2e4f6a7b8c9d"), 2)],
                    new AddressDto("1 Example Street", null, "Sampleton", "1234 AB", "NL"),
                    "EUR",
                    Tip: 1.5m))
            .Produces<OrderQuote>()
            .WithName("QuoteOrder");

        // Staff's list over every customer's orders, so a permission of its own stands where the buyer's list has an
        // owner; what it shows of a buyer takes a second one, which the handler reads (ADR-274).
        group
            .MapGet(
                "/",
                async (
                    string? cursor,
                    int? limit,
                    string? status,
                    DateTimeOffset? placedFrom,
                    DateTimeOffset? placedBefore,
                    bool? review,
                    Guid? orderId,
                    IDispatcher dispatcher,
                    CancellationToken ct) =>
                {
                    CursorPage<StaffOrderDto> page = await dispatcher.QueryAsync(
                        new GetOrdersQuery(
                            cursor,
                            limit ?? GetOrdersHandler.DefaultLimit,
                            status,
                            placedFrom,
                            placedBefore,
                            review,
                            orderId),
                        ct);

                    return Results.Ok(page);
                })
            .RequireAuthorization(OrderingPermissions.List)
            .Produces<CursorPage<StaffOrderDto>>()
            .WithName("GetOrders");

        // A request record, since the reason is parsed here and the origin is not the caller's to state (§11.4).
        group
            .MapPost(
                "/{id:guid}/cancel",
                async (
                    Guid id,
                    CancelOrderRequest request,
                    IDispatcher dispatcher,
                    CancellationToken ct) =>
                {
                    if (!CancellationReasons.TryParse(request.Reason, out CancellationReason reason))
                    {
                        return Results.ValidationProblem(
                            new Dictionary<string, string[]>
                            {
                                [nameof(request.Reason)] = ["Not a known cancellation reason."]
                            });
                    }

                    // Every other code is a fact only the workflow can state; from a caller it is a claim nobody
                    // checks, recorded on the order and counted on orders.cancelled (ADR-087).
                    if (reason != CancellationReason.CustomerRequest)
                    {
                        return Results.ValidationProblem(
                            new Dictionary<string, string[]>
                            {
                                [nameof(request.Reason)] =
                                [
                                    $"A caller cancels with {CustomerReason}; the other reasons are the workflow's."
                                ]
                            });
                    }

                    Result result = await dispatcher.SendAsync(
                        new CancelOrderCommand(id, reason, CommandOrigin.User),
                        ct);

                    return result.ToHttpResult();
                })
            .RequireAuthorization(OrderingPermissions.Cancel)
            // Order.Cancel returns on a cancelled order, and cancelled is terminal (§5.4).
            .RetrySafe(RetrySafety.Convergent)
            .WithRequestExample(new CancelOrderRequest(CancellationReasons.ToCode(CancellationReason.CustomerRequest)))
            .WithName("CancelOrder");

        // Behind orders:write, as placing is: what is accepted is bought. Whose order it is, the handler asks.
        MapAnswer(group, "accept", accept: true).WithName("AcceptProposal");
        MapAnswer(group, "decline", accept: false).WithName("DeclineProposal");
        MapPriceAnswer(group, "accept", accept: true).WithName("AcceptPriceProposal");
        MapPriceAnswer(group, "decline", accept: false).WithName("DeclinePriceProposal");

        // The saga's own word, not the buyer's: no customer is on the instance (ADR-028), so a staff permission
        // stands where an ownership check cannot, and no row is 404 for a finalised saga and an unknown order alike.
        group
            .MapProcessState("/{id:guid}/saga", id => new GetSagaStateQuery(id))
            .RequireAuthorization(OrderingPermissions.SagaRead)
            .WithName("GetOrderSagaState");
    }

    private static RouteHandlerBuilder MapAnswer(RouteGroupBuilder group, string answer, bool accept) =>
        group
            .MapPost(
                "/{id:guid}/proposals/{proposalId:guid}/" + answer,
                async (Guid id, Guid proposalId, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result result = await dispatcher.SendAsync(new AnswerProposalCommand(id, proposalId, accept), ct);

                    return result.ToHttpResult();
                })
            .RequireAuthorization(OrderingPermissions.Write)
            // A proposal closes once, and the same answer given again finds it so (ADR-335).
            .RetrySafe(RetrySafety.Convergent);

    /// <summary>The same for a new price on an unpaid order, whose proposals are kept apart from an amendment's.
    /// </summary>
    private static RouteHandlerBuilder MapPriceAnswer(RouteGroupBuilder group, string answer, bool accept) =>
        group
            .MapPost(
                "/{id:guid}/price-proposals/{proposalId:guid}/" + answer,
                async (Guid id, Guid proposalId, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    Result result = await dispatcher.SendAsync(
                        new AnswerPriceProposalCommand(id, proposalId, accept),
                        ct);

                    return result.ToHttpResult();
                })
            .RequireAuthorization(OrderingPermissions.Write)
            .RetrySafe(RetrySafety.Convergent);
}

/// <summary>A string reason, so an unknown one is a 400 naming the field rather than a binding failure.</summary>
public sealed record CancelOrderRequest(string Reason);
