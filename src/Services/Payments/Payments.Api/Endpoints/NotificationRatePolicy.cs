using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Payments.Application.Provider;

namespace Payments.Api.Endpoints;

/// <summary>ADR-236's bound on the notification ingress, a fixed window partitioned by the channel.</summary>
/// <remarks>
/// ADR-236: the route is anonymous until the signature is read, so the limit is taken first. Every name that is
/// no configured channel shares one partition, or a caller could open as many windows as it can spell names.
/// </remarks>
public sealed class NotificationRatePolicy(
    IPaymentChannels channels,
    IOptions<NotificationIngressOptions> options,
    NotificationMetrics metrics)
    : IRateLimiterPolicy<string>
{
    /// <summary>The limiter policy the ingress route requires.</summary>
    public const string Name = "payment-notifications";

    public Func<OnRejectedContext, CancellationToken, ValueTask>? OnRejected { get; } = (context, _) =>
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        metrics.Count(Tag(channels, context.HttpContext), NotificationMetrics.Limited);

        return ValueTask.CompletedTask;
    };

    public RateLimitPartition<string> GetPartition(HttpContext httpContext) =>
        RateLimitPartition.GetFixedWindowLimiter(
            Tag(channels, httpContext),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = options.Value.PermitLimit,
                Window = TimeSpan.FromSeconds(options.Value.WindowSeconds),
                QueueLimit = 0
            });

    /// <summary>The configured channel a request names, or the one tag every other name shares.</summary>
    internal static string Tag(IPaymentChannels channels, HttpContext http) =>
        http.GetRouteValue("channel") is string channel && channels.Holds(channel)
            ? channel
            : NotificationMetrics.UnknownChannel;
}
