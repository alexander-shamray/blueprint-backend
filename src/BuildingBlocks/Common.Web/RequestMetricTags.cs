using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Common.Web;

/// <summary>
/// Tags <c>http.server.request.duration</c> with what its own tags do not say: the status a gRPC answer carries under
/// an HTTP 200, and that a response was an event stream, held open on purpose.
/// </summary>
/// <remarks>Read from the response, so a proxy tags the stream it relays as the host behind it does (§13.6).</remarks>
internal sealed class RequestMetricTags : IStartupFilter
{
    // deploy/canary holds both names to the labels its queries and §13.6's alerts select on.
    private const string GrpcStatus = "rpc.grpc.status_code";
    private const string Streamed = "http.response.streamed";

    private const string GrpcStatusHeader = "grpc-status";

    // The protocol's highest status, UNAUTHENTICATED. Anything past it is the peer's text and no label value.
    private const int HighestStatus = 16;

    private const int Cancelled = 1;
    private const int Unknown = 2;

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
        app =>
        {
            app.Use(following => async context =>
            {
                try
                {
                    await following(context);
                }
                finally
                {
                    Tag(context);
                }
            });

            next(app);
        };

    private static void Tag(HttpContext context)
    {
        // Absent where nothing listens to the metric.
        if (context.Features.Get<IHttpMetricsTagsFeature>() is not { } metric)
            return;

        string contentType = context.Response.ContentType ?? string.Empty;

        if (contentType.StartsWith("text/event-stream", StringComparison.OrdinalIgnoreCase))
            metric.Tags.Add(new KeyValuePair<string, object?>(Streamed, "true"));
        else if (contentType.StartsWith("application/grpc", StringComparison.OrdinalIgnoreCase)
            && StatusOf(context) is { } status)
        {
            // A handler its caller has left throws on the cancelled token, which gRPC answers as its own fault.
            bool left = status == Unknown && context.RequestAborted.IsCancellationRequested;
            metric.Tags.Add(new KeyValuePair<string, object?>(GrpcStatus, left ? Cancelled : status));
        }
    }

    // In the trailers, or among the headers of an answer that has no body.
    private static int? StatusOf(HttpContext context)
    {
        string? sent = context.Features.Get<IHttpResponseTrailersFeature>()?.Trailers[GrpcStatusHeader];
        sent ??= context.Response.Headers[GrpcStatusHeader];

        return int.TryParse(sent, NumberStyles.None, CultureInfo.InvariantCulture, out int status)
            && status <= HighestStatus
                ? status
                : null;
    }
}
