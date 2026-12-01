using System.Net.Http.Json;
using Common.Assistant.Protocol;
using Common.TestSupport;
using MassTransit;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Web.Bff.Assistant;
using Web.Bff.ProductImages;
using Xunit;

namespace Web.Bff.Tests;

/// <summary>ADR-223: the assistant's release holds no broker or store credential and serves the assistant.</summary>
public sealed class AssistantOnlyHostTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_assistant_release_starts_and_answers_with_no_broker_and_no_store()
    {
        await using AssistantFactory factory = Alone();
        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, Guid.CreateVersion7().ToString());

        AssistantStatus? status = await client.GetFromJsonAsync<AssistantStatus>("/v1/assistant", Ct);

        status.ShouldNotBeNull().Enabled.ShouldBeTrue();
    }

    [Fact]
    public void The_assistant_release_registers_neither_the_bus_nor_the_upload_signer()
    {
        using AssistantFactory factory = Alone();

        factory.Services.GetService<IBusControl>().ShouldBeNull("the projection's consumers are web-bff's alone");
        factory.Services.GetService<ProductImageUploads>().ShouldBeNull("no route here signs an upload");
    }

    [Fact]
    public void The_assistant_release_maps_the_assistant_and_health_alone()
    {
        using AssistantFactory factory = Alone();

        string[] patterns = [.. factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Select(e => e.RoutePattern.RawText ?? "")];

        patterns.ShouldContain(p => p.StartsWith("/v1/assistant", StringComparison.Ordinal));
        patterns.ShouldAllBe(p =>
            p.StartsWith("/v1/assistant", StringComparison.Ordinal) ||
            p.StartsWith("/health", StringComparison.Ordinal));
    }

    [Fact]
    public void Without_the_switch_the_host_still_refuses_to_start_with_no_broker()
    {
        // So the tests above prove the switch, not a host that never needed the broker.
        Exception refusal = StartRefusal.Ask(() => new AssistantFactory([.. Blanked]), f => f.CreateClient());

        refusal.Message.ShouldContain("ConnectionStrings:RabbitMq");
    }

    /// <summary>
    /// Blanked rather than unset, so an exported environment variable cannot refill them, as the options tests
    /// blank theirs.
    /// </summary>
    private static IEnumerable<KeyValuePair<string, string?>> Blanked =>
    [
        new("ConnectionStrings:RabbitMq", ""),
        new($"{ObjectStoreOptions.SectionName}:Endpoint", ""),
        new($"{ObjectStoreOptions.SectionName}:Bucket", ""),
        new($"{ObjectStoreOptions.SectionName}:Region", ""),
        new($"{ObjectStoreOptions.SectionName}:AccessKey", ""),
        new($"{ObjectStoreOptions.SectionName}:SecretKey", "")
    ];

    private static AssistantFactory Alone() =>
        new([.. Blanked, new($"{AssistantOptions.SectionName}:{nameof(AssistantOptions.Only)}", "true")]);
}
