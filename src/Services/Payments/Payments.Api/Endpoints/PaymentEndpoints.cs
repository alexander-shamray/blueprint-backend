using Common.Application;
using Common.Web;
using Payments.Application.Admin.GetPayment;
using Payments.Application.Channels.GetPaymentChannels;
using Payments.Application.Intents.GetPaymentAction;
using Payments.Application.Refunds.RefundPayment;
using Payments.Domain.Refunds;

namespace Payments.Api.Endpoints;

public static class PaymentEndpoints
{
    public static void MapPaymentEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder admin = app
            .MapGroup("/v1/payments")
            .WithTags("Payments")
            .RequireAuthorization(PaymentsPermissions.Admin);

        admin
            .MapGet(
                "/{orderId:guid}",
                async (Guid orderId, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    PaymentView? payment = await dispatcher.QueryAsync(new GetPaymentQuery(orderId), ct);

                    return payment is null ? Results.NotFound() : Results.Ok(payment);
                })
            .WithName("GetPayment");

        // ADR-258: an operator's refund of money a payment took. The body carries the refund's id, which is the
        // provider's idempotency identity, so the answer is the payment as the refund left it, whichever try made it.
        admin
            .MapPost(
                "/{orderId:guid}/refunds",
                async (
                    Guid orderId,
                    RefundPaymentRequest request,
                    ICurrentUser user,
                    IDispatcher dispatcher,
                    CancellationToken ct) =>
                {
                    Result result = await dispatcher.SendAsync(
                        new RefundPaymentCommand(
                            orderId,
                            request.RefundId,
                            request.Amount,
                            request.Currency,
                            request.Reason,
                            request.Lines,
                            request.Sequence,
                            user.TryGetId(out Guid caller) ? caller : null),
                        ct);

                    if (result.IsFailure)
                        return result.ToHttpResult();

                    return Results.Ok(await dispatcher.QueryAsync(new GetPaymentQuery(orderId), ct));
                })

            // ADR-058: the refund's id is taken once, so a repeat converges on what the first try left.
            .RetrySafe(RetrySafety.Convergent)
            .WithRequestExample(
                new RefundPaymentRequest(
                    Guid.Parse("0199b0c4-2f6e-7c11-8a4d-6e1f3a5b7c9d"),
                    12.50m,
                    "EUR",
                    "goods_returned",
                    [new RefundLine(Guid.Parse("0199b0c4-1d2e-7a33-9c58-2b7d4e6f8a10"), 2m, 12.50m)]))
            .Produces<PaymentView>()
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("RefundPayment");

        // ADR-235: a group of its own, since a customer holds no permission; the query answers only the order's own
        // customer, and nothing may cache a value whose bearer can pay. A supplement is read by its sequence (ADR-372).
        app
            .MapGroup("/v1/payments")
            .WithTags("Payments")
            .RequireAuthorization()
            .MapGet(
                "/{orderId:guid}/action",
                async (
                    Guid orderId,
                    HttpContext http,
                    IDispatcher dispatcher,
                    int? sequence,
                    CancellationToken ct) =>
                {
                    http.Response.Headers.CacheControl = "no-store";

                    PaymentActionView? action = await dispatcher.QueryAsync(
                        new GetPaymentActionQuery(orderId, sequence ?? 0),
                        ct);

                    return action is null ? Results.NotFound() : Results.Ok(action);
                })
            .WithName("GetPaymentAction");

        // What a client offers at checkout, for whoever may place an order; one a customer names is judged later.
        app
            .MapGroup("/v1/payments")
            .WithTags("Payments")
            .RequireAuthorization()
            .MapGet(
                "/channels",
                async (IDispatcher dispatcher, CancellationToken ct) =>
                    Results.Ok(await dispatcher.QueryAsync(new GetPaymentChannelsQuery(), ct)))
            .Produces<IReadOnlyList<PaymentChannelView>>()
            .WithName("GetPaymentChannels");
    }
}

/// <summary>A refund an operator asks for (ADR-258), of the live attempt unless Sequence is above zero.</summary>
/// <param name="RefundId">The caller's id for this refund, which makes a second try a replay of the first.</param>
/// <param name="Amount">At most what that payment captured, less every refund made or on its way.</param>
/// <param name="Reason">A short code for a person, kept with the refund and sent to the provider.</param>
/// <param name="Lines">The order's lines the money is for, together no more than the amount (ADR-361).</param>
public sealed record RefundPaymentRequest(
    Guid RefundId,
    decimal Amount,
    string Currency,
    string Reason,
    IReadOnlyList<RefundLine>? Lines = null,
    int Sequence = 0);
