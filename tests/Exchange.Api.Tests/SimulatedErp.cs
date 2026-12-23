using System.Net.Http.Headers;
using ErpSimulator;
using Microsoft.AspNetCore.Builder;
using Xunit;

namespace Exchange.Api.Tests;

/// <summary>The protocol's simulator on loopback, started afresh, since it forgets everything as it ends (§14.1).
/// </summary>
internal sealed class SimulatedErp : IAsyncDisposable
{
    private readonly WebApplication _app;

    private SimulatedErp(WebApplication app) => _app = app;

    public static async Task<SimulatedErp> StartAsync()
    {
        WebApplication app = ErpSimulatorApp.Build(
            ["--urls=http://127.0.0.1:0", "--Logging:LogLevel:Default=None"],
            TimeProvider.System);
        await app.StartAsync(TestContext.Current.CancellationToken);

        return new SimulatedErp(app);
    }

    public HttpClient Client()
    {
        HttpClient client = new() { BaseAddress = new Uri(_app.Urls.First()) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "any");

        return client;
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
