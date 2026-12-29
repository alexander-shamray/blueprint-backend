using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Ordering.Application.Privacy;

namespace Ordering.Api;

/// <summary>Translates <see cref="CustomerLockNotTakenException"/> into §10.5's 503, or a 429 where the lock's queue is
/// full, with <c>Retry-After</c>.</summary>
/// <remarks>Not 500, because the fault is contention and the request took no effect (§10.5). The full queue is the
/// caller's own doing and no fault of the service's (ADR-430).</remarks>
internal sealed class CustomerLockNotTakenExceptionHandler(IProblemDetailsService problemDetails) : IExceptionHandler
{
    // Seconds, a judgement and not a measured figure: the holder is a transaction in flight.
    internal const string RetryAfterSeconds = "5";

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is not CustomerLockNotTakenException refusal)
            return false;

        int status = refusal.QueueFull
            ? StatusCodes.Status429TooManyRequests
            : StatusCodes.Status503ServiceUnavailable;
        httpContext.Response.StatusCode = status;
        httpContext.Response.Headers.RetryAfter = RetryAfterSeconds;

        await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = new ProblemDetails
            {
                Status = status,
                // No customer id in the body: the resource name carries one.
                Detail = refusal.QueueFull
                    ? "Too many requests for this customer are waiting already. Retry."
                    : "Another request for this customer is being applied. Retry.",
                Extensions = { ["code"] = "order.customer_busy" }
            }
        });

        return true;
    }
}
