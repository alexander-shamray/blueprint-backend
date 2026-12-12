using Common.Application;
using Common.Contracts.Catalog.V1;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Infrastructure.Projections;
using Ordering.TestSupport;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>The product names over the real table, from a publication and a rename in either order (ADR-333).
/// </summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ProductNameProjectionTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset At = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly Guid _product = Guid.CreateVersion7();

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_rename_replaces_the_published_name_and_a_redelivered_publication_does_not_bring_it_back()
    {
        await HandleAsync(Published("Rye bread", At));
        await HandleAsync(Renamed("Dark rye bread", At.AddDays(1)));
        await HandleAsync(Published("Rye bread", At));

        (await NameAsync()).ShouldBe("Dark rye bread");
    }

    [Fact]
    public async Task A_rename_that_outran_its_publication_stands()
    {
        await HandleAsync(Renamed("Dark rye bread", At.AddDays(1)));
        await HandleAsync(Published("Rye bread", At));

        (await NameAsync()).ShouldBe("Dark rye bread", "ADR-075's stamps order the two queues' events");
    }

    [Fact]
    public async Task An_older_rename_does_not_replace_a_newer_one()
    {
        await HandleAsync(Renamed("Dark rye bread", At.AddDays(2)));
        await HandleAsync(Renamed("Rye loaf", At.AddDays(1)));

        (await NameAsync()).ShouldBe("Dark rye bread");
    }

    [Theory]
    [InlineData(" ")]
    [InlineData(null)]
    public async Task A_name_the_column_cannot_hold_is_dropped_and_the_one_before_it_stands(string? unstorable)
    {
        await HandleAsync(Published("Rye bread", At));

        await HandleAsync(Renamed(unstorable ?? new string('n', 201), At.AddDays(1)));

        (await NameAsync()).ShouldBe("Rye bread", "the price in the same message must not wait on it");
    }

    private Task<string> NameAsync() =>
        fixture.ScalarAsync<string>("SELECT Value = Name FROM ordering.Products WHERE ProductId = {0}", _product);

    private ProductPublished Published(string name, DateTimeOffset at) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = Guid.CreateVersion7(),
            OccurredAt = at,
            ProductId = _product,
            Name = name,
            ThumbnailUrl = null,
            Amount = 2.50m,
            Currency = "EUR"
        };

    private ProductRenamed Renamed(string name, DateTimeOffset at) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = Guid.CreateVersion7(),
            OccurredAt = at,
            ProductId = _product,
            Name = name,
            Names = new Dictionary<string, string>()
        };

    private async Task HandleAsync<TEvent>(TEvent integrationEvent)
        where TEvent : class
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        await scope.ServiceProvider
            .GetServices<IIntegrationEventHandler<TEvent>>()
            .Single(h => h is ProductNameProjection)
            .HandleAsync(integrationEvent, TestContext.Current.CancellationToken);
    }
}
