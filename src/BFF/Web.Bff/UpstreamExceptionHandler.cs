using Grpc.Core;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Polly.CircuitBreaker;
using Polly.RateLimiting;
using Polly.Timeout;

namespace Web.Bff;

/// <summary>§9.7's third rule for this host: a clear error for an upstream failure, decided in advance.</summary>
/// <remarks>One table for every hop, so no title names a service: the route says which one was asked (§10.5).</remarks>
internal sealed class UpstreamExceptionHandler(IProblemDetailsService problemDetails) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is not RpcException rpc)
            return false;

        // A buyer who left cancels the call: answered as the host's exception handler answers an aborted request, a
        // 499 and no error line. Only then, so a status the peer sent while the buyer waits is left to the switch.
        if (rpc.StatusCode == StatusCode.Cancelled && httpContext.RequestAborted.IsCancellationRequested)
        {
            httpContext.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
            return true;
        }

        (int status, string title) = rpc.StatusCode switch
        {
            // The BFF built the request from the caller's own input, so the caller has to change something.
            StatusCode.InvalidArgument => (StatusCodes.Status400BadRequest, "Invalid request"),

            // 503 rather than 502, because it is the status that says "try again later".
            StatusCode.Unavailable or StatusCode.DeadlineExceeded =>
                (StatusCodes.Status503ServiceUnavailable, "A service this request needs is temporarily unavailable"),

            // A failure in the client pipeline has no gRPC status: Grpc.Net.Client raises Internal and keeps the
            // cause in Status.DebugException.
            StatusCode.Internal when IsTransient(rpc.Status.DebugException) =>
                (StatusCodes.Status503ServiceUnavailable, "A service this request needs is temporarily unavailable"),

            _ => (StatusCodes.Status500InternalServerError, "Upstream call failed")
        };

        // Left unhandled rather than written as a 500, so it is logged and reaches §13.2's error metrics.
        if (status == StatusCodes.Status500InternalServerError)
            return false;

        httpContext.Response.StatusCode = status;

        // The gRPC detail is not copied: §10.5 gives a client one error shape, not a passthrough.
        await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = new ProblemDetails
            {
                Status = status,
                Title = title
            }
        });

        return true;
    }

    /// <summary>The causes the resilience pipeline ends with, a closed list so any other fault stays a 500.</summary>
    private static bool IsTransient(Exception? cause) =>
        cause is HttpRequestException or
            TimeoutRejectedException or
            BrokenCircuitException or
            RateLimiterRejectedException;
}
