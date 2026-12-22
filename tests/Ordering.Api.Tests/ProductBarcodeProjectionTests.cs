using Common.Application;
using Common.Contracts.Catalog.V1;
using Microsoft.Extensions.DependencyInjection;
using Ordering.Infrastructure.Projections;
using Ordering.TestSupport;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>The product barcodes over the real tables, from a publication and a change in either order (ADR-360).
/// </summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ProductBarcodeProjectionTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset At = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly Guid _product = Guid.CreateVersion7();

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_change_replaces_the_whole_set_and_a_redelivered_publication_does_not_bring_it_back()
    {
        await HandleAsync(Published(["1", "2"], At));
        (await BarcodesAsync()).ShouldBe("1,2");

        await HandleAsync(Changed(["2", "3"], At.AddDays(1)));
        await HandleAsync(Published(["1", "2"], At));

        (await BarcodesAsync()).ShouldBe("2,3");
    }

    [Fact]
    public async Task A_change_that_took_every_barcode_off_stands_though_it_leaves_no_row()
    {
        await HandleAsync(Changed([], At.AddDays(1)));
        await HandleAsync(Published(["1"], At));

        (await BarcodesAsync()).ShouldBe("", "its stamp says so where no barcode can");
    }

    [Fact]
    public async Task A_publication_from_before_the_member_says_nothing()
    {
        await HandleAsync(Published(null, At.AddDays(1)));
        await HandleAsync(Changed(["1"], At));

        (await BarcodesAsync()).ShouldBe("1", "an absent member must not stamp the set as empty");
    }

    [Fact]
    public async Task Codes_apart_by_case_alone_are_two_and_one_the_column_cannot_hold_is_dropped()
    {
        await HandleAsync(Published(["ab", "AB", "AB", " ", new string('1', 65)], At));

        (await BarcodesAsync()).ShouldBe("AB,ab");
    }

    private Task<string> BarcodesAsync() =>
        fixture.ScalarAsync<string>(
            "SELECT Value = COALESCE(STRING_AGG(Barcode, ',') WITHIN GROUP (ORDER BY Barcode), '') " +
            "FROM ordering.ProductBarcodes WHERE ProductId = {0}",
            _product);

    private ProductPublished Published(IReadOnlyList<string>? barcodes, DateTimeOffset at) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = Guid.CreateVersion7(),
            OccurredAt = at,
            ProductId = _product,
            Name = "Rye bread",
            ThumbnailUrl = null,
            Amount = 2.50m,
            Currency = "EUR",
            Barcodes = barcodes
        };

    private ProductIdentifiersChanged Changed(IReadOnlyList<string> barcodes, DateTimeOffset at) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = Guid.CreateVersion7(),
            OccurredAt = at,
            ProductId = _product,
            ExternalId = null,
            Barcodes = barcodes
        };

    private async Task HandleAsync<TEvent>(TEvent integrationEvent)
        where TEvent : class
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        await scope.ServiceProvider
            .GetServices<IIntegrationEventHandler<TEvent>>()
            .Single(h => h is ProductBarcodeProjection)
            .HandleAsync(integrationEvent, TestContext.Current.CancellationToken);
    }
}
