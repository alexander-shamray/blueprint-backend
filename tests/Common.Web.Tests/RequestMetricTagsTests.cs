using System.Globalization;
using Common.TestSupport;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace Common.Web.Tests;

/// <summary>The request metric's added tags, read out of a host that made <c>AddCommonWebDefaults</c>' call.</summary>
public class RequestMetricTagsTests
{
    // The names deploy/canary and the alerts select on, so written out rather than read from the middleware.
    private const string GrpcStatus = "rpc.grpc.status_code";
    private const string Streamed = "http.response.streamed";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The tags of the one request <paramref name="answer"/> served.</summary>
    private static async Task<IReadOnlyDictionary<string, object?>> TagsOfAsync(
        RequestDelegate answer,
        bool throws = false)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OTEL_EXPORTER_OTLP_TIMEOUT"] = "200",
            [AuthenticationExtensions.AuthorityKey] = TelemetryHost.Authority
        });
        builder.AddCommonWebDefaults();

        await using WebApplication app = builder.Build();
        app.MapGet("/", answer).AllowAnonymous();
        await app.StartAsync(Ct);

        using RecordedRequests requests = new(app.Services);
        using HttpClient client = app.GetTestClient();
        if (throws)
        {
            await Should.ThrowAsync<Exception>(() => client.GetStringAsync("/", Ct));
        }
        else
        {
            using HttpResponseMessage response = await client.GetAsync("/", Ct);
            _ = await response.Content.ReadAsStringAsync(Ct);
        }

        return await requests.NextAsync(Ct);
    }

    private static async Task Grpc(HttpContext context, string status, bool trailer)
    {
        context.Response.ContentType = "application/grpc";
        if (!trailer)
        {
            context.Response.Headers["grpc-status"] = status;

            return;
        }

        await context.Response.Body.WriteAsync(new byte[5], Ct);
        context.Response.AppendTrailer("grpc-status", status);
    }

    [Theory]
    [InlineData("0", true)]
    [InlineData("2", true)]
    [InlineData("13", false)]
    [InlineData("16", false)]
    public async Task A_grpc_answers_status_is_a_tag_wherever_it_was_sent(string status, bool trailer)
    {
        IReadOnlyDictionary<string, object?> tags = await TagsOfAsync(context => Grpc(context, status, trailer));

        tags["http.response.status_code"].ShouldBe(200);
        tags[GrpcStatus].ShouldBe(int.Parse(status, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("17")]
    [InlineData("-1")]
    [InlineData("INTERNAL")]
    public async Task A_status_the_protocol_does_not_define_is_no_tag(string status)
    {
        IReadOnlyDictionary<string, object?> tags =
            await TagsOfAsync(context => Grpc(context, status, trailer: false));

        tags.ShouldNotContainKey(GrpcStatus);
    }

    [Fact]
    public async Task A_grpc_status_on_an_answer_that_is_not_grpc_is_no_tag()
    {
        IReadOnlyDictionary<string, object?> tags = await TagsOfAsync(context =>
        {
            context.Response.Headers["grpc-status"] = "13";

            return context.Response.WriteAsJsonAsync("no", Ct);
        });

        tags.ShouldNotContainKey(GrpcStatus);
        tags.ShouldNotContainKey(Streamed);
    }

    [Theory]
    [InlineData("text/event-stream")]
    [InlineData("text/event-stream; charset=utf-8")]
    public async Task An_event_stream_is_tagged_as_streamed(string contentType)
    {
        IReadOnlyDictionary<string, object?> tags = await TagsOfAsync(context =>
        {
            context.Response.ContentType = contentType;

            return context.Response.WriteAsync(": open\n\n", Ct);
        });

        tags[Streamed].ShouldBe("true");
    }

    [Fact]
    public async Task A_stream_that_ends_in_an_exception_is_still_tagged()
    {
        IReadOnlyDictionary<string, object?> tags = await TagsOfAsync(
            async context =>
            {
                context.Response.ContentType = "text/event-stream";
                await context.Response.WriteAsync(": open\n\n", Ct);

                throw new InvalidOperationException("the stream broke");
            },
            throws: true);

        tags[Streamed].ShouldBe("true");
    }
}
