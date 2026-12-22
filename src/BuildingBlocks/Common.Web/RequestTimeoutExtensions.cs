using System.Data.Common;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Common.Web;

/// <summary>§9.7's request deadline, answered with §10.5's 504 row.</summary>
/// <remarks>
/// Cooperative: it cancels <c>RequestAborted</c>, so a handler that drops its token runs on. An endpoint opts out
/// with <c>DisableRequestTimeout</c> (§9.7).
/// </remarks>
public static class RequestTimeoutExtensions
{
    /// <summary>§10.5's <c>code</c> for a request the host ended at its deadline.</summary>
    public const string TimedOutCode = "request.timed_out";

    public static IServiceCollection AddCommonRequestTimeouts(this IServiceCollection services, TimeSpan timeout) =>
        services.AddRequestTimeouts(options => options.DefaultPolicy = new RequestTimeoutPolicy
        {
            Timeout = timeout,
            TimeoutStatusCode = StatusCodes.Status504GatewayTimeout,
            WriteTimeoutResponse = WriteTimedOutAsync
        });

    /// <summary>The framework's middleware, handed as a cancellation any fault raised past the deadline, and a
    /// cancelled command's once the caller has left.</summary>
    /// <remarks>Translated here, since the middleware clears its feature before §10.5's handlers run.</remarks>
    public static IApplicationBuilder UseCommonRequestTimeouts(this IApplicationBuilder app) =>
        app
            .UseRequestTimeouts()
            .Use(async (context, next) =>
            {
                try
                {
                    await next(context);
                }
                catch (Exception fault) when (!context.Response.HasStarted && IsCancellation(context, fault))
                {
                    throw new OperationCanceledException(fault.Message, fault, context.RequestAborted);
                }
            });

    private static bool IsCancellation(HttpContext context, Exception fault)
    {
        if (fault is OperationCanceledException)
            return false;

        // Past the deadline the 504 is the answer whatever the fault; the middleware logs it as the inner exception.
        if (context.Features.Get<IHttpRequestTimeoutFeature>()?.RequestTimeoutToken.IsCancellationRequested is true)
            return true;

        // A caller who left: only what a cancelled command throws, so a defect is still logged as one.
        return context.RequestAborted.IsCancellationRequested &&
            (fault is DbException || fault.InnerException is DbException);
    }

    private static async Task WriteTimedOutAsync(HttpContext context)
    {
        IProblemDetailsService problems = context.RequestServices.GetRequiredService<IProblemDetailsService>();

        // Try, so a caller that accepts no problem body still gets the middleware's 504, with no body.
        await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status504GatewayTimeout,
                // Its effect is unknown, since the deadline may fall after a commit (§10.5).
                Detail = "The request did not complete within the deadline. Whether it took effect is unknown.",
                Extensions = { ["code"] = TimedOutCode }
            }
        });
    }
}
