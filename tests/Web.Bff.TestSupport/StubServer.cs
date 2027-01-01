using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Web.Bff.TestSupport;

/// <summary>A real gRPC server on a loopback port, which each stub of a called service runs on.</summary>
public static class StubServer
{
    /// <summary>Starts the server with <paramref name="stub"/> in reach of the services mapped onto it.</summary>
    public static async Task<WebApplication> StartAsync<TStub>(TStub stub, Action<IEndpointRouteBuilder> map)
        where TStub : class
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        // Listen, as ListenLocalhost refuses port 0; Http2 alone, as a cleartext default refuses gRPC's HTTP/2.
        builder.WebHost.ConfigureKestrel(o =>
            o.Listen(IPAddress.Loopback, 0, listen => listen.Protocols = HttpProtocols.Http2));

        builder.Services.AddGrpc();
        builder.Services.AddSingleton(stub);

        WebApplication app = builder.Build();
        map(app);

        await app.StartAsync();

        return app;
    }
}
