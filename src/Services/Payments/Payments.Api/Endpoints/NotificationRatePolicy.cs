using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Payments.Application.Provider;

namespace Payments.Api.Endpoints;

/// <summary>ADR-244's coarse bound on the notification ingress, a fixed window by sending address.</summary>
/// <remarks>
/// ADR-244: taken before the signature is read, for what reading one costs, and by address rather than channel, so
/// a caller refused its signature spends its own window and not the one a channel's signed deliveries arrive in.
/// </remarks>
public sealed class NotificationRatePolicy(
    IPaymentChannels channels,
    IOptions<NotificationIngressOptions> options,
    NotificationMetrics metrics)
    : IRateLimiterPolicy<string>
{
    /// <summary>The limiter policy the ingress route requires.</summary>
    public const string Name = "payment-notifications";

    // A key no address prints as, since an address is digits, dots and colons.
    private const string NoPeer = "none";

    public Func<OnRejectedContext, CancellationToken, ValueTask>? OnRejected { get; } = (context, _) =>
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        metrics.Count(Tag(channels, context.HttpContext), NotificationMetrics.Limited);

        return ValueTask.CompletedTask;
    };

    public RateLimitPartition<string> GetPartition(HttpContext httpContext) =>
        RateLimitPartition.GetFixedWindowLimiter(
            Address(httpContext),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = options.Value.AddressPermitLimit,
                Window = TimeSpan.FromSeconds(options.Value.WindowSeconds),
                QueueLimit = 0
            });

    /// <summary>The configured channel a request names, or the one tag every other name shares.</summary>
    /// <remarks>A metric's tag, never a partition: which channels exist is not a caller's to learn (ADR-241).</remarks>
    internal static string Tag(IPaymentChannels channels, HttpContext http) =>
        http.GetRouteValue("channel") is string channel && channels.Holds(channel)
            ? channel
            : NotificationMetrics.UnknownChannel;

    // ADR-244: the peer as the connection gives it. The route sits behind ADR-065's fence, where a workload holds one
    // address; with no peer at all, every such request shares one window.
    private static string Address(HttpContext http) =>
        http.Connection.RemoteIpAddress is { } address
            ? (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString()
            : NoPeer;
}
