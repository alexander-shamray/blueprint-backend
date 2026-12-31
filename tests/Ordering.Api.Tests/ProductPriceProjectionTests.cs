using System.Data.Common;
using System.Diagnostics.Metrics;
using System.Globalization;
using Common.Application;
using Common.Contracts.Catalog.V1;
using Common.TestSupport;
using Dapper;
using Microsoft.Data.SqlClient;
using Ordering.Application.Orders;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Infrastructure.Projections;
using Ordering.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>§6.6's price projection against the real table, resolved through the interfaces §6.2 scans.</summary>
/// <remarks>Resolved, never constructed, since the §6.2 scan registers public classes only.</remarks>
[Collection(nameof(IntegrationCollection))]
public sealed class ProductPriceProjectionTests(ServiceFixture fixture) : IAsyncLifetime
{
    /// <summary>Fixed instants, because every assertion here is about which of two timestamps is larger.</summary>
    private static readonly DateTimeOffset Published = new(2026, 8, 1, 9, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset Later = Published.AddHours(1);

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_published_product_becomes_an_available_row_at_its_price()
    {
        Guid product = Guid.CreateVersion7();

        await HandleAsync(Publish(product, 19.99m, "EUR", Published));

        (await AmountAsync(product)).ShouldBe(19.99m);
        (await IsAvailableAsync(product)).ShouldBeTrue(
            "the insert branch writes IsAvailable = 1 rather than leaning on the column default, so a " +
            "product republished after being discontinued comes back");
        (await UpdatedAtAsync(product)).ShouldBe(Published);
    }

    [Fact]
    public async Task The_same_event_delivered_twice_leaves_one_row_untouched()
    {
        // At-least-once is the ordinary case (§9.4); the MATCHED branch's guard refuses an equal OccurredAt.
        Guid product = Guid.CreateVersion7();
        ProductPublished published = Publish(product, 19.99m, "EUR", Published);

        await HandleAsync(published);
        await HandleAsync(published);

        (await RowCountAsync(product)).ShouldBe(1);
        (await AmountAsync(product)).ShouldBe(19.99m);
    }

    [Fact]
    public async Task A_newer_price_replaces_an_older_one()
    {
        Guid product = Guid.CreateVersion7();
        await HandleAsync(Publish(product, 19.99m, "EUR", Published));

        await HandleAsync(PriceOf(product, 24.99m, "EUR", Later));

        (await AmountAsync(product)).ShouldBe(24.99m);
        (await UpdatedAtAsync(product)).ShouldBe(Later);
    }

    [Fact]
    public async Task A_stale_price_does_not_overwrite_a_newer_one()
    {
        // The out-of-order guard, whose failure would be silent: yesterday's amount on the write path.
        Guid product = Guid.CreateVersion7();
        await HandleAsync(Publish(product, 24.99m, "EUR", Later));

        await HandleAsync(PriceOf(product, 19.99m, "EUR", Published));

        (await AmountAsync(product)).ShouldBe(
            24.99m,
            "the MATCHED branch fires only when target.UpdatedAt < @OccurredAt, so the older event is a " +
            "no-op rather than the last writer");
        (await UpdatedAtAsync(product)).ShouldBe(Later);
    }

    [Fact]
    public async Task A_discontinued_product_stops_being_readable_without_losing_its_price()
    {
        Guid product = Guid.CreateVersion7();
        await HandleAsync(Publish(product, 19.99m, "EUR", Published));

        await HandleAsync(Discontinue(product, Later));

        (await IsAvailableAsync(product)).ShouldBeFalse();
        (await AmountAsync(product)).ShouldBe(
            19.99m,
            "§6.6 flags rather than deletes, because an order placed last month has to stay explicable");
        (await ReadPriceAsync(product, "EUR")).ShouldBeNull(
            "the reader filters on IsAvailable, so the customer meets the same ProductsUnavailable as for " +
            "a product this service holds no price for at all");
    }

    [Fact]
    public async Task A_stale_discontinue_does_not_withdraw_a_newer_price()
    {
        // The UPDATE's own out-of-order guard, UpdatedAt <= @OccurredAt, on the rows a discontinue finds.
        Guid product = Guid.CreateVersion7();
        await HandleAsync(Publish(product, 19.99m, "EUR", Later));

        await HandleAsync(Discontinue(product, Published));

        (await IsAvailableAsync(product)).ShouldBeTrue();
    }

    [Fact]
    public async Task A_price_published_after_a_withdrawal_makes_the_product_orderable_again()
    {
        Guid product = Guid.CreateVersion7();
        await HandleAsync(Publish(product, 19.99m, "EUR", Published));
        await HandleAsync(Discontinue(product, Later));

        await HandleAsync(PriceOf(product, 29.99m, "EUR", Later.AddHours(1)));

        (await IsAvailableAsync(product)).ShouldBeTrue(
            "IsAvailable = 1 on the update branch is what makes re-listing a product a price event rather " +
            "than an operator's UPDATE");
        (await ReadPriceAsync(product, "EUR")).ShouldBe(Money.Of(29.99m, "EUR"));
    }

    [Fact]
    public async Task A_withdrawal_covers_every_currency_the_product_is_priced_in()
    {
        // ProductDiscontinued carries no currency, so a product is withdrawn whole.
        Guid product = Guid.CreateVersion7();
        await HandleAsync(Publish(product, 19.99m, "EUR", Published));
        await HandleAsync(PriceOf(product, 17.99m, "GBP", Published));

        await HandleAsync(Discontinue(product, Later));

        (await RowCountAsync(product)).ShouldBe(2);
        (await ReadPriceAsync(product, "EUR")).ShouldBeNull();
        (await ReadPriceAsync(product, "GBP")).ShouldBeNull();
    }

    [Fact]
    public async Task A_withdrawal_that_arrives_before_any_price_still_withdraws_the_product()
    {
        // §9.4 guarantees no ordering, and the NOT MATCHED branch has no row to compare against, so the
        // withdrawal must survive having nothing to write to (§6.6).
        Guid product = Guid.CreateVersion7();

        await HandleAsync(Discontinue(product, Later));
        await HandleAsync(Publish(product, 19.99m, "EUR", Published));

        (await IsAvailableAsync(product)).ShouldBeFalse(
            "the product was withdrawn after this price was published, so the row the late publish " +
            "creates must not be orderable — a discontinued product back on sale is the failure");
        (await ReadPriceAsync(product, "EUR")).ShouldBeNull();
    }

    [Fact]
    public async Task A_withdrawal_reaches_a_currency_it_had_never_seen_a_price_for()
    {
        // A stale price in an unseen currency inserts a fresh row, which only a product-level withdrawal reaches.
        Guid product = Guid.CreateVersion7();
        await HandleAsync(Publish(product, 19.99m, "EUR", Published));

        await HandleAsync(Discontinue(product, Later));
        await HandleAsync(PriceOf(product, 17.99m, "GBP", Published.AddMinutes(1)));

        (await ReadPriceAsync(product, "GBP")).ShouldBeNull(
            "the GBP price predates the withdrawal, so projecting it late must not make the product " +
            "orderable in a currency the withdrawal never saw");
    }

    [Fact]
    public async Task A_stale_second_discontinue_does_not_move_the_withdrawal_back()
    {
        // The watermark MERGE's MATCHED guard: a redelivered older withdrawal must not undo a newer one.
        Guid product = Guid.CreateVersion7();
        await HandleAsync(Discontinue(product, Later));
        await HandleAsync(Discontinue(product, Published));

        await HandleAsync(PriceOf(product, 17.99m, "GBP", Published.AddMinutes(30)));

        (await ReadPriceAsync(product, "GBP")).ShouldBeNull(
            "the price predates the later withdrawal, so a watermark moved back to the earlier one would " +
            "list it");
    }

    [Fact]
    public async Task A_newer_second_discontinue_moves_the_withdrawal_forward()
    {
        // The watermark MERGE's MATCHED branch: a product withdrawn twice is withdrawn as of the later one.
        Guid product = Guid.CreateVersion7();
        await HandleAsync(Discontinue(product, Published));
        await HandleAsync(Discontinue(product, Later));

        await HandleAsync(PriceOf(product, 17.99m, "GBP", Published.AddMinutes(30)));

        (await ReadPriceAsync(product, "GBP")).ShouldBeNull(
            "the price predates the second withdrawal, so a watermark left at the first would list it");
    }

    [Fact]
    public async Task A_price_published_after_a_withdrawal_relists_a_currency_that_was_never_priced()
    {
        // A comparison rather than a flag, so a price newer than the withdrawal re-lists the product.
        Guid product = Guid.CreateVersion7();
        await HandleAsync(Discontinue(product, Published));

        await HandleAsync(PriceOf(product, 17.99m, "GBP", Later));

        (await ReadPriceAsync(product, "GBP")).ShouldBe(Money.Of(17.99m, "GBP"));
    }

    /// <summary>A tie in <c>OccurredAt</c> ends withdrawn in either order, since only a later event re-lists.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_withdrawal_wins_a_tie_with_a_price_in_either_order(bool withdrawFirst)
    {
        // Seeded strictly earlier, so both events below apply to a row that already exists.
        Guid product = Guid.CreateVersion7();
        await HandleAsync(Publish(product, 9.99m, "EUR", Published));

        if (withdrawFirst)
        {
            await HandleAsync(Discontinue(product, Later));
            await HandleAsync(PriceOf(product, 19.99m, "EUR", Later));
        }
        else
        {
            await HandleAsync(PriceOf(product, 19.99m, "EUR", Later));
            await HandleAsync(Discontinue(product, Later));
        }

        (await IsAvailableAsync(product)).ShouldBeFalse(
            "a tie is not 'later', so it cannot re-list a withdrawn product — and the answer must not " +
            "depend on which of the two the broker happened to deliver first");
    }

    [Fact]
    public async Task Two_currencies_are_two_rows_rather_than_the_second_overwriting_the_first()
    {
        Guid product = Guid.CreateVersion7();

        await HandleAsync(Publish(product, 19.99m, "EUR", Published));
        await HandleAsync(PriceOf(product, 17.99m, "GBP", Published));

        (await RowCountAsync(product)).ShouldBe(
            2,
            "the source clause matches on currency as well as product, which is what makes the composite " +
            "primary key mean something");
        (await ReadPriceAsync(product, "EUR")).ShouldBe(Money.Of(19.99m, "EUR"));
        (await ReadPriceAsync(product, "GBP")).ShouldBe(Money.Of(17.99m, "GBP"));
    }

    [Fact]
    public async Task A_lower_cased_contract_currency_is_stored_upper_cased_and_the_reader_finds_it()
    {
        // Nothing on the wire normalises, so the projection upper-cases what ProjectedPriceReader then looks up.
        Guid product = Guid.CreateVersion7();

        await HandleAsync(Publish(product, 19.99m, "eur", Published));

        (await CurrencyAsync(product)).ShouldBe("EUR");
        (await ReadPriceAsync(product, "EUR")).ShouldBe(Money.Of(19.99m, "EUR"));
    }

    [Fact]
    public async Task A_suspended_product_stops_being_readable_and_a_resumed_one_is_readable_again()
    {
        Guid product = Guid.CreateVersion7();
        await HandleAsync(Publish(product, 19.99m, "EUR", Published));

        await HandleAsync(Suspend(product, Later));

        (await ReadPriceAsync(product, "EUR")).ShouldBeNull(
            "the reader leaves out a product whose newest suspension event is ProductSuspended (ADR-291)");
        (await IsAvailableAsync(product)).ShouldBeTrue("the mark is its own, so the price row is not touched");

        await HandleAsync(Resume(product, Later.AddHours(1)));

        (await ReadPriceAsync(product, "EUR")).ShouldBe(Money.Of(19.99m, "EUR"));
    }

    [Fact]
    public async Task A_price_that_arrives_for_a_suspended_product_is_stored_and_does_not_make_it_orderable()
    {
        // Unlike a withdrawal, which a later price overrides: only ProductResumed lifts the mark (ADR-291).
        Guid product = Guid.CreateVersion7();
        await HandleAsync(Publish(product, 19.99m, "EUR", Published));
        await HandleAsync(Suspend(product, Later));

        await HandleAsync(PriceOf(product, 24.99m, "EUR", Later.AddHours(1)));

        (await AmountAsync(product)).ShouldBe(24.99m);
        (await ReadPriceAsync(product, "EUR")).ShouldBeNull();
    }

    [Fact]
    public async Task A_suspension_that_arrives_before_the_products_publication_still_holds()
    {
        // The mark is keyed on the product alone, so it needs no price row to exist first.
        Guid product = Guid.CreateVersion7();

        await HandleAsync(Suspend(product, Later));
        await HandleAsync(Publish(product, 19.99m, "EUR", Published));

        (await ReadPriceAsync(product, "EUR")).ShouldBeNull();
    }

    [Fact]
    public async Task A_stale_suspension_does_not_undo_a_newer_resumption()
    {
        Guid product = Guid.CreateVersion7();
        await HandleAsync(Publish(product, 19.99m, "EUR", Published));

        await HandleAsync(Resume(product, Later.AddHours(1)));
        await HandleAsync(Suspend(product, Later));

        (await ReadPriceAsync(product, "EUR")).ShouldBe(
            Money.Of(19.99m, "EUR"),
            "the MATCHED branch fires only when target.ChangedAt < @OccurredAt, so the older event is a no-op");
    }

    [Fact]
    public async Task A_resumption_does_not_put_a_withdrawn_product_back_on_sale()
    {
        Guid product = Guid.CreateVersion7();
        await HandleAsync(Publish(product, 19.99m, "EUR", Published));
        await HandleAsync(Suspend(product, Later));
        await HandleAsync(Discontinue(product, Later.AddHours(1)));

        await HandleAsync(Resume(product, Later.AddHours(2)));

        (await ReadPriceAsync(product, "EUR")).ShouldBeNull("the two marks are independent, and each must be clear");
    }

    [Fact]
    public async Task A_published_unit_and_step_reach_the_reader_in_every_currency()
    {
        Guid product = Guid.CreateVersion7();
        await HandleAsync(Publish(product, 12.40m, "EUR", Published) with { Unit = "KGM", QuantityStep = 0.25m });
        await HandleAsync(PriceOf(product, 13m, "USD", Later));

        PricedProduct? euro = await ReadPricedAsync(product, "EUR");
        PricedProduct? dollar = await ReadPricedAsync(product, "USD");

        euro.ShouldNotBeNull();
        euro.Unit.ShouldBe("KGM");
        euro.QuantityStep.ShouldBe(0.25m);
        dollar.ShouldNotBeNull();
        dollar.Unit.ShouldBe("KGM", "the unit is the product's, and a price event carries none");
        dollar.QuantityStep.ShouldBe(0.25m);
    }

    [Fact]
    public async Task A_product_whose_publication_has_not_arrived_is_read_as_a_piece()
    {
        // As every product published before the table was: no event wrote its unit row (ADR-311).
        Guid product = Guid.CreateVersion7();
        await HandleAsync(PriceOf(product, 13m, "EUR", Published));

        PricedProduct? priced = await ReadPricedAsync(product, "EUR");

        priced.ShouldNotBeNull();
        priced.Unit.ShouldBe("C62");
        priced.QuantityStep.ShouldBe(1m);
    }

    [Fact]
    public async Task A_published_tax_category_reaches_the_reader_and_a_republish_fills_one_the_row_lacks()
    {
        Guid product = Guid.CreateVersion7();
        await HandleAsync(Publish(product, 12.40m, "EUR", Published));
        (await ReadPricedAsync(product, "EUR")).ShouldNotBeNull().TaxCategory.ShouldBeNull();

        await HandleAsync(Publish(product, 12.40m, "EUR", Later) with { TaxCategory = "moon-cheese" });
        await HandleAsync(Publish(product, 12.40m, "EUR", Published));

        (await ReadPricedAsync(product, "EUR")).ShouldNotBeNull().TaxCategory.ShouldBe("moon-cheese");
    }

    [Fact]
    public async Task A_tax_category_no_table_could_name_leaves_the_product_orderable_and_uncategorised()
    {
        Guid product = Guid.CreateVersion7();

        await HandleAsync(Publish(product, 12.40m, "EUR", Published) with { TaxCategory = "Zero Rated" });

        (await ReadPricedAsync(product, "EUR")).ShouldNotBeNull().TaxCategory.ShouldBeNull();
    }

    [Fact]
    public async Task A_redelivered_publication_keeps_the_unit_it_first_wrote()
    {
        Guid product = Guid.CreateVersion7();
        ProductPublished published =
            Publish(product, 12.40m, "EUR", Published) with { Unit = "KGM", QuantityStep = 0.5m };

        await HandleAsync(published);
        await HandleAsync(published);

        (await ReadPricedAsync(product, "EUR")).ShouldNotBeNull().QuantityStep.ShouldBe(0.5m);
    }

    [Theory]
    [InlineData("XYZ", "1")]
    [InlineData("KGM", "0")]
    [InlineData("C62", "0.5")]
    public async Task A_publication_with_a_unit_or_step_ADR_268_refuses_writes_nothing(string unit, string step)
    {
        Guid product = Guid.CreateVersion7();
        ProductPublished published = Publish(product, 12.40m, "EUR", Published) with
        {
            Unit = unit,
            QuantityStep = decimal.Parse(step, CultureInfo.InvariantCulture)
        };

        await Should.ThrowAsync<InvalidOperationException>(() => HandleAsync(published));

        (await RowCountAsync(product)).ShouldBe(0, "an order for the product would otherwise judge the bad step");
    }

    /// <summary>Concurrent deliveries for one key converge on one row with the newest event's amount.</summary>
    /// <remarks>It cannot catch <c>WITH (HOLDLOCK)</c> being removed, a failure §9.8's retry would repair.</remarks>
    [Fact]
    public async Task One_product_and_currency_under_concurrent_delivery_is_still_one_row()
    {
        Guid product = Guid.CreateVersion7();

        await Task.WhenAll(
            Enumerable
                .Range(0, 8)
                .Select(i => HandleAsync(PriceOf(product, 10m + i, "EUR", Published.AddMinutes(i)))));

        (await RowCountAsync(product)).ShouldBe(1);
        (await AmountAsync(product)).ShouldBe(
            17m,
            "the guard makes the newest event the winner whatever order the eight ran in");
    }

    /// <summary>A delivery locks its own currency's row alone, so deliveries of one key cannot meet on a second row
    /// in opposite orders and deadlock.</summary>
    [Fact]
    public async Task A_price_lands_while_another_currency_of_the_product_is_locked()
    {
        Guid product = Guid.CreateVersion7();
        await HandleAsync(Publish(product, 19.99m, "EUR", Published));
        await HandleAsync(PriceOf(product, 17.99m, "GBP", Published));

        await using SqlConnection holder = new(fixture.ConnectionString);
        await holder.OpenAsync(TestContext.Current.CancellationToken);
        await using DbTransaction held =
            await holder.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await holder.ExecuteAsync(
            new CommandDefinition(
                """
                UPDATE ordering.ProductPrices
                SET Amount = Amount
                WHERE ProductId = @product
                    AND Currency = CAST('GBP' AS char(3));
                """,
                new { product },
                held,
                cancellationToken: TestContext.Current.CancellationToken));

        await HandleAsync(PriceOf(product, 24.99m, "EUR", Later))
            .WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);

        (await ReadPriceAsync(product, "EUR")).ShouldBe(Money.Of(24.99m, "EUR"));
    }

    [Fact]
    public async Task A_currency_longer_than_the_column_is_refused_rather_than_cut_to_another()
    {
        Guid product = Guid.CreateVersion7();

        await Should.ThrowAsync<SqlException>(() => HandleAsync(PriceOf(product, 12m, "EURO", Published)));

        (await RowCountAsync(product)).ShouldBe(0);
    }

    [Fact]
    public async Task A_changed_price_records_how_late_it_landed()
    {
        Guid product = Guid.CreateVersion7();
        await HandleAsync(Publish(product, 10m, "EUR", Published));

        using RecordedMeasurements recorded = Record();
        await HandleAtAsync(PriceOf(product, 12m, "EUR", Later), Later.AddSeconds(90));

        Lags(recorded).ShouldBe([90d]);
    }

    [Fact]
    public async Task The_same_event_again_records_nothing()
    {
        Guid product = Guid.CreateVersion7();
        await HandleAsync(Publish(product, 10m, "EUR", Published));
        PriceChanged change = PriceOf(product, 12m, "EUR", Later);

        using RecordedMeasurements recorded = Record();
        await HandleAtAsync(change, Later.AddSeconds(5));
        await HandleAtAsync(change, Later.AddSeconds(400));

        Lags(recorded).ShouldBe([5d]);
    }

    [Fact]
    public async Task A_stale_change_records_nothing()
    {
        Guid product = Guid.CreateVersion7();
        await HandleAsync(Publish(product, 10m, "EUR", Later));

        using RecordedMeasurements recorded = Record();
        await HandleAtAsync(PriceOf(product, 12m, "EUR", Published), Later);

        Lags(recorded).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_first_price_records_nothing()
    {
        Guid product = Guid.CreateVersion7();

        using RecordedMeasurements recorded = Record();
        await HandleAtAsync(PriceOf(product, 12m, "EUR", Published), Later);

        (await AmountAsync(product)).ShouldBe(12m);
        Lags(recorded).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_republished_price_that_did_not_move_records_nothing()
    {
        Guid product = Guid.CreateVersion7();
        await HandleAsync(Publish(product, 12m, "EUR", Published));

        using RecordedMeasurements recorded = Record();
        await HandleAtAsync(PriceOf(product, 12m, "EUR", Later), Later.AddDays(3));

        (await UpdatedAtAsync(product)).ShouldBe(Later);
        Lags(recorded).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_publication_records_nothing()
    {
        Guid product = Guid.CreateVersion7();
        await HandleAsync(Publish(product, 10m, "EUR", Published));

        using RecordedMeasurements recorded = Record();
        await HandleAtAsync(Publish(product, 12m, "EUR", Later), Later.AddSeconds(90));

        (await AmountAsync(product)).ShouldBe(12m);
        Lags(recorded).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_currency_in_lower_case_is_the_same_row()
    {
        Guid product = Guid.CreateVersion7();
        await HandleAsync(Publish(product, 10m, "EUR", Published));

        using RecordedMeasurements recorded = Record();
        await HandleAtAsync(PriceOf(product, 12m, "eur", Later), Later.AddSeconds(90));

        (await RowCountAsync(product)).ShouldBe(1);
        (await AmountAsync(product)).ShouldBe(12m);
        Lags(recorded).ShouldBe([90d]);
    }

    [Fact]
    public async Task A_write_that_fails_records_nothing()
    {
        Guid product = Guid.CreateVersion7();
        await HandleAsync(Publish(product, 10m, "EUR", Published));
        PriceChanged change = PriceOf(product, 12m, "EUR", Later);
        IDbConnectionFactory down = Substitute.For<IDbConnectionFactory>();
        down.Create().Returns(_ => throw new InvalidOperationException("The database is down."));

        using RecordedMeasurements recorded = Record();
        await Should.ThrowAsync<InvalidOperationException>(() => HandleAtAsync(change, Later.AddSeconds(30), down));

        Lags(recorded).ShouldBeEmpty();

        // The retry is measured once, at the instant it landed.
        await HandleAtAsync(change, Later.AddSeconds(150));

        Lags(recorded).ShouldBe([150d]);
    }

    [Fact]
    public async Task A_clock_ahead_of_ours_records_zero()
    {
        Guid product = Guid.CreateVersion7();
        await HandleAsync(Publish(product, 10m, "EUR", Published));

        using RecordedMeasurements recorded = Record();
        await HandleAtAsync(PriceOf(product, 12m, "EUR", Later), Later.AddSeconds(-3));

        Lags(recorded).ShouldBe([0d]);
    }

    private static ProductPublished Publish(Guid product, decimal amount, string currency, DateTimeOffset at) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = Guid.CreateVersion7(),
            OccurredAt = at,
            ProductId = product,
            Name = "A product",
            ThumbnailUrl = null,
            Amount = amount,
            Currency = currency
        };

    private static PriceChanged PriceOf(Guid product, decimal amount, string currency, DateTimeOffset at) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = Guid.CreateVersion7(),
            OccurredAt = at,
            ProductId = product,
            Amount = amount,
            Currency = currency
        };

    private static ProductDiscontinued Discontinue(Guid product, DateTimeOffset at) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = Guid.CreateVersion7(),
            OccurredAt = at,
            ProductId = product
        };

    private static ProductSuspended Suspend(Guid product, DateTimeOffset at) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = Guid.CreateVersion7(),
            OccurredAt = at,
            ProductId = product
        };

    private static ProductResumed Resume(Guid product, DateTimeOffset at) =>
        new()
        {
            MessageId = Guid.CreateVersion7(),
            CorrelationId = Guid.CreateVersion7(),
            OccurredAt = at,
            ProductId = product
        };

    /// <summary>One scope per delivery, as the consumer gives a handler.</summary>
    private async Task HandleAsync<TEvent>(TEvent integrationEvent)
        where TEvent : class
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        // Picked out, since a publication has a handler for its name as well (ADR-333).
        await scope.ServiceProvider
            .GetServices<IIntegrationEventHandler<TEvent>>()
            .Single(h => h is ProductPriceProjection)
            .HandleAsync(integrationEvent, TestContext.Current.CancellationToken);
    }

    /// <summary>The host's own instrument, so a projection that records on another meter fails here.</summary>
    private RecordedMeasurements Record() =>
        new(fixture.Factory.Services.GetRequiredService<IMeterFactory>(), PriceCopyMetrics.MeterName);

    private static double[] Lags(RecordedMeasurements recorded) =>
        [.. recorded.For("pricing.copy.lag").Select(m => m.Value)];

    /// <summary>The host's projection with a clock the test holds, and with other connections where a case needs
    /// them.</summary>
    private async Task HandleAtAsync<TEvent>(
        TEvent integrationEvent,
        DateTimeOffset now,
        IDbConnectionFactory? connections = null)
        where TEvent : class
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();
        object[] given = connections is null
            ? [new FakeTimeProvider(now)]
            : [new FakeTimeProvider(now), connections];

        object projection = ActivatorUtilities.CreateInstance<ProductPriceProjection>(scope.ServiceProvider, given);

        await ((IIntegrationEventHandler<TEvent>)projection).HandleAsync(
            integrationEvent,
            TestContext.Current.CancellationToken);
    }

    /// <summary>The real §6.4 port over the row the projection wrote, so the table's two halves meet.</summary>
    private async Task<Money?> ReadPriceAsync(Guid product, string currency) =>
        (await ReadPricedAsync(product, currency))?.UnitPrice;

    private async Task<PricedProduct?> ReadPricedAsync(Guid product, string currency)
    {
        await using AsyncServiceScope scope = fixture.Factory.Services.CreateAsyncScope();

        IReadOnlyDictionary<ProductId, PricedProduct> prices = await scope.ServiceProvider
            .GetRequiredService<IProductPriceReader>()
            .GetAsync([new ProductId(product)], currency, TestContext.Current.CancellationToken);

        return prices.GetValueOrDefault(new ProductId(product));
    }

    private Task<int> RowCountAsync(Guid product) =>
        fixture.ScalarAsync<int>(
            "SELECT Value = COUNT(*) FROM ordering.ProductPrices WHERE ProductId = {0}",
            product);

    private Task<decimal> AmountAsync(Guid product) =>
        fixture.ScalarAsync<decimal>(
            "SELECT Value = Amount FROM ordering.ProductPrices WHERE ProductId = {0}",
            product);

    private Task<bool> IsAvailableAsync(Guid product) =>
        fixture.ScalarAsync<bool>(
            "SELECT Value = IsAvailable FROM ordering.ProductPrices WHERE ProductId = {0}",
            product);

    private Task<DateTimeOffset> UpdatedAtAsync(Guid product) =>
        fixture.ScalarAsync<DateTimeOffset>(
            "SELECT Value = UpdatedAt FROM ordering.ProductPrices WHERE ProductId = {0}",
            product);

    private Task<string> CurrencyAsync(Guid product) =>
        fixture.ScalarAsync<string>(
            "SELECT Value = Currency FROM ordering.ProductPrices WHERE ProductId = {0}",
            product);
}
