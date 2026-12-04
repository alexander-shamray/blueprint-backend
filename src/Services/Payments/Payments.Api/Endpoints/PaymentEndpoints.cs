using Common.Application;
using Payments.Application.Admin.GetPayment;
using Payments.Application.Intents.GetPaymentAction;

namespace Payments.Api.Endpoints;

public static class PaymentEndpoints
{
    public static void MapPaymentEndpoints(this IEndpointRouteBuilder app)
    {
        app
            .MapGroup("/v1/payments")
            .WithTags("Payments")
            .RequireAuthorization(PaymentsPermissions.Admin)
            .MapGet(
                "/{orderId:guid}",
                async (Guid orderId, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    PaymentView? payment = await dispatcher.QueryAsync(new GetPaymentQuery(orderId), ct);

                    return payment is null ? Results.NotFound() : Results.Ok(payment);
                })
            .WithName("GetPayment");

        // ADR-235: a group of its own, since a customer holds no permission; the query answers only the order's own
        // customer, and nothing may cache a value whose bearer can pay.
        app
            .MapGroup("/v1/payments")
            .WithTags("Payments")
            .RequireAuthorization()
            .MapGet(
                "/{orderId:guid}/action",
                async (Guid orderId, HttpContext http, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    http.Response.Headers.CacheControl = "no-store";

                    PaymentActionView? action = await dispatcher.QueryAsync(new GetPaymentActionQuery(orderId), ct);

                    return action is null ? Results.NotFound() : Results.Ok(action);
                })
            .WithName("GetPaymentAction");
    }
}
