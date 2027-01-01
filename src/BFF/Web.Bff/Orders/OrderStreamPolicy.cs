// Removed with: Ordering
using System.Threading.RateLimiting;
using Common.Application;
using Microsoft.AspNetCore.RateLimiting;

namespace Web.Bff.Orders;

/// <summary>ADR-222's bound on the order event streams one buyer holds open, partitioned by the subject.</summary>
/// <remarks>
/// Its own rejection, so the refusal carries this route's code and not the assistant's: the host-wide rejection
/// <see cref="Assistant.DependencyInjection.AddCustomerAssistant"/> sets answers every policy that has none.
/// </remarks>
public sealed class OrderStreamPolicy : IRateLimiterPolicy<Guid>
{
    /// <summary>The limiter policy the <c>…/events</c> route requires.</summary>
    public const string Name = "order-stream";

    /// <summary>The streams one buyer may hold open at once: a few tabs and devices (ADR-222).</summary>
    public const int StreamsPerCustomer = 4;

    /// <summary>The 429's <c>code</c> when a buyer already holds as many streams as the bound (§10.5).</summary>
    public const string TooManyStreamsCode = "order.too_many_streams";

    public Func<OnRejectedContext, CancellationToken, ValueTask>? OnRejected { get; } = async (context, _) =>
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;

        // Try, so a caller that accepts no problem body still gets the 429 (§10.3).
        await context.HttpContext.RequestServices
            .GetRequiredService<IProblemDetailsService>()
            .TryWriteAsync(new ProblemDetailsContext
            {
                HttpContext = context.HttpContext,
                ProblemDetails =
                {
                    Status = StatusCodes.Status429TooManyRequests,
                    Title = "Too many requests",
                    Detail = "This buyer holds as many order event streams open as this host allows.",
                    Extensions = { ["code"] = TooManyStreamsCode }
                }
            });
    };

    // A subject that is not a GUID owns no order, so its request is the route's 404 and holds no stream (§11.4).
    public RateLimitPartition<Guid> GetPartition(HttpContext httpContext) =>
        httpContext.RequestServices.GetRequiredService<ICurrentUser>().TryGetId(out Guid buyer)
            ? RateLimitPartition.GetConcurrencyLimiter(
                buyer,
                _ => new ConcurrencyLimiterOptions { PermitLimit = StreamsPerCustomer, QueueLimit = 0 })
            : RateLimitPartition.GetNoLimiter(Guid.Empty);
}
