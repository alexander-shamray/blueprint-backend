using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace Common.Web.Tests;

/// <summary>§9.7's port split over real loopback listeners, with a POST standing in for a gRPC method.</summary>
public class GrpcPortTests
{
    private const string Rest = "/v1/things";
    private const string Method = "/probe.v1.Probe/Read";

    private static int[] FreePorts(int count)
    {
        // Held together until every port is chosen, since a listener closed at once hands its port to the next.
        TcpListener[] held = [.. Enumerable.Range(0, count).Select(_ => new TcpListener(IPAddress.Loopback, 0))];
        try
        {
            foreach (TcpListener listener in held)
                listener.Start();

            return [.. held.Select(listener => ((IPEndPoint)listener.LocalEndpoint).Port)];
        }
        finally
        {
            foreach (TcpListener listener in held)
                listener.Dispose();
        }
    }

    private static WebApplication Build(Action<WebApplicationBuilder> configure)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddGrpcPort();
        configure(builder);

        WebApplication app = builder.Build();
        app.MapGet(Rest, () => Results.Ok());

        RouteGroupBuilder grpc = app.MapGrpcPort();
        grpc.MapPost(Method, () => Results.Ok());

        // What gRPC maps beside a service, for a service it does not know.
        grpc.MapPost("{service}/{method}", () => Results.Ok());

        return app;
    }

    private static async Task<(WebApplication App, int RestPort, int GrpcPort)> StartAsync()
    {
        int[] ports = FreePorts(2);
        WebApplication app = Build(builder => builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Kestrel:Endpoints:Rest:Url"] = $"http://127.0.0.1:{ports[0]}",
                ["Kestrel:Endpoints:Rest:Protocols"] = "Http1",
                ["Kestrel:Endpoints:Grpc:Url"] = $"http://127.0.0.1:{ports[1]}",
                ["Kestrel:Endpoints:Grpc:Protocols"] = "Http2"
            }));
        await app.StartAsync(TestContext.Current.CancellationToken);

        return (app, ports[0], ports[1]);
    }

    private static async Task<HttpStatusCode> AskAsync(
        HttpMethod verb,
        int port,
        string path,
        Version version,
        string? host = null)
    {
        using HttpClient client = new();
        using HttpRequestMessage request = new(verb, $"http://127.0.0.1:{port}{path}")
        {
            Version = version,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
        request.Headers.Host = host;

        using HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        return response.StatusCode;
    }

    [Fact]
    public async Task Each_surface_answers_on_its_own_port()
    {
        (WebApplication app, int rest, int grpc) = await StartAsync();
        await using (app)
        {
            (await AskAsync(HttpMethod.Get, rest, Rest, HttpVersion.Version11)).ShouldBe(HttpStatusCode.OK);
            (await AskAsync(HttpMethod.Post, grpc, Method, HttpVersion.Version20)).ShouldBe(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task A_rest_path_on_the_grpc_port_is_not_found()
    {
        (WebApplication app, int rest, int grpc) = await StartAsync();
        await using (app)
        {
            (await AskAsync(HttpMethod.Get, grpc, Rest, HttpVersion.Version20)).ShouldBe(HttpStatusCode.NotFound);

            // The Host header is the caller's to write, so it chooses no port.
            (await AskAsync(HttpMethod.Get, grpc, Rest, HttpVersion.Version20, $"127.0.0.1:{rest}"))
                .ShouldBe(HttpStatusCode.NotFound);
        }
    }

    [Fact]
    public async Task A_grpc_method_on_the_rest_port_is_not_found()
    {
        (WebApplication app, int rest, _) = await StartAsync();
        await using (app)
            (await AskAsync(HttpMethod.Post, rest, Method, HttpVersion.Version11)).ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_host_that_declares_no_grpc_port_serves_its_rest_surface_alone()
    {
        await using WebApplication app = Build(builder => builder.WebHost.UseUrls("http://127.0.0.1:0"));
        await app.StartAsync(TestContext.Current.CancellationToken);
        int port = new Uri(app.Urls.Single()).Port;

        (await AskAsync(HttpMethod.Get, port, Rest, HttpVersion.Version11)).ShouldBe(HttpStatusCode.OK);
        (await AskAsync(HttpMethod.Post, port, Method, HttpVersion.Version11)).ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_server_with_no_socket_serves_both()
    {
        await using WebApplication app = Build(builder => builder.WebHost.UseTestServer());
        await app.StartAsync(TestContext.Current.CancellationToken);
        using HttpClient client = app.GetTestClient();
        CancellationToken ct = TestContext.Current.CancellationToken;

        (await client.GetAsync(Rest, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.PostAsync(Method, null, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
