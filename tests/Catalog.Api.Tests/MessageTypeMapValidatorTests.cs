using Catalog.TestSupport;
using Common.Contracts;
using Common.Infrastructure.Outbox;
using Common.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Catalog.Api.Tests;

/// <summary>§9.4's refusal of a duplicate <c>FullName</c> at start, made eager by the map's validator.</summary>
public class MessageTypeMapValidatorTests
{
    [Fact]
    public async Task A_duplicate_persisted_name_stops_the_host_from_starting()
    {
        Exception refusal = await RefusalAsync();

        refusal.Message.ShouldContain("cannot distinguish");
    }

    [Fact]
    public async Task A_host_whose_types_are_distinct_starts()
    {
        // The other direction, so the test above cannot pass on an unrelated refusal to start.
        using HostSmokeTests.UnreachableInfrastructureFactory factory = new();

        await Should.NotThrowAsync(factory.StartAsync);
    }

    // One assembly twice. This one, since Common.Contracts holds no event on a platform that has none yet (ADR-459).
    private static Task<Exception> RefusalAsync() =>
        StartRefusal.AskAsync(() => new DuplicateTypeSourceFactory(), factory => factory.StartAsync());

    private sealed class DuplicateTypeSourceFactory() : CatalogApiFactory(
        "Server=catalog-sql.invalid,1433;Database=Catalog;User Id=sa;" +
        "Password=not-a-real-password;Encrypt=False;Connect Timeout=1",
        "amqp://guest:guest@catalog-rabbit.invalid:5672")
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            builder.ConfigureServices(services =>
                services
                    .Single(d => d.ServiceType == typeof(MessageTypeSource))
                    .ImplementationInstance
                    .ShouldBeOfType<MessageTypeSource>()
                    .Add(typeof(Doubled).Assembly)
                    .Add(typeof(Doubled).Assembly));
        }
    }

    private sealed record Doubled(Guid MessageId, Guid CorrelationId, DateTimeOffset OccurredAt) : IIntegrationEvent;
}

file static class FactoryExtensions
{
    /// <summary>Starts the host and nothing else, where <c>CreateClient</c> would also make a request.</summary>
    public static async Task StartAsync(this CatalogApiFactory factory)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        await Task.CompletedTask;
    }
}
