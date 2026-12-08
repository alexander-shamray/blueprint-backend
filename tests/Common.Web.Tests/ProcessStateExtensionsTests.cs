using System.Net;
using System.Text.Json;
using Common.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Common.Web.Tests;

/// <summary>The one read of a process's state, as a service maps it (ADR-277).</summary>
public class ProcessStateExtensionsTests
{
    private static readonly Guid Known = Guid.Parse("0199b0c4-8b21-7c53-8e7f-4a6b8c9d0e1f");

    [Fact]
    public async Task An_instance_answers_the_shape_and_what_its_service_adds()
    {
        await using WebApplication app = await StartAsync();

        HttpResponseMessage response =
            await app.GetTestClient().GetAsync($"/probes/{Known}", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using JsonDocument body = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        // The wire's own spelling, since a client of any service reads these five names and no type of ours.
        JsonElement state = body.RootElement;
        state.GetProperty("process").GetString().ShouldBe("probe");
        state.GetProperty("id").GetGuid().ShouldBe(Known);
        state.GetProperty("state").GetString().ShouldBe("Waiting");
        state.GetProperty("since").ValueKind.ShouldBe(JsonValueKind.Null);
        state.GetProperty("waitsFor").EnumerateArray().Select(w => w.GetString()).ShouldBe(["an_answer"]);
        state.GetProperty("extra").GetString().ShouldBe("own");
    }

    [Fact]
    public async Task No_instance_is_404()
    {
        await using WebApplication app = await StartAsync();

        HttpResponseMessage response = await app.GetTestClient()
            .GetAsync($"/probes/{Guid.CreateVersion7()}", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_document_is_told_both_answers()
    {
        await using WebApplication app = await StartAsync();

        Endpoint endpoint = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .ShouldHaveSingleItem();

        endpoint.Metadata
            .GetOrderedMetadata<IProducesResponseTypeMetadata>()
            .Select(m => (m.StatusCode, m.Type))
            .ShouldBe(
                [
                    (StatusCodes.Status200OK, typeof(Probe)),
                    (StatusCodes.Status404NotFound, typeof(Microsoft.AspNetCore.Mvc.ProblemDetails))
                ],
                ignoreOrder: true);
    }

    private static async Task<WebApplication> StartAsync()
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IDispatcher, StubDispatcher>();

        WebApplication app = builder.Build();
        app.MapProcessState("/probes/{id:guid}", id => new GetProbe(id));
        await app.StartAsync(TestContext.Current.CancellationToken);

        return app;
    }

    private sealed record Probe(Guid Id, string Extra)
        : ProcessState("probe", Id, "Waiting", Since: null, ["an_answer"]);

    private sealed record GetProbe(Guid Id) : IQuery<Probe?>;

    private sealed class StubDispatcher : IDispatcher
    {
        public Task<TResult> SendAsync<TResult>(ICommand<TResult> command, CancellationToken ct = default) =>
            throw new NotSupportedException("a read sends no command");

        public Task<TResult> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken ct = default) =>
            Task.FromResult((TResult)(object?)(query is GetProbe { Id: var id } && id == Known
                ? new Probe(id, "own")
                : null)!);
    }
}
