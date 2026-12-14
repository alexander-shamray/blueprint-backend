using System.Net;
using System.Net.Http.Json;
using Common.Application;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Ordering.Application.Orders;
using Ordering.Application.Orders.PlaceOrder;
using Ordering.Application.Orders.Pricing;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Ordering.Infrastructure.Pricing;
using Ordering.TestSupport;
using Shouldly;
using Xunit;
using PricingRegistration = Ordering.Infrastructure.Pricing.DependencyInjection;

namespace Ordering.Api.Tests;

/// <summary>An order priced by a step that waits on a third party, through the host's own pipeline (ADR-347).</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ExternalPricingTests(ServiceFixture fixture) : IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task The_step_is_asked_outside_the_transaction_and_an_outage_spends_neither_the_order_nor_its_key()
    {
        Asked asked = new(downOn: 1);
        await using WebApplicationFactory<Program> host = Host(asked);
        using HttpClient client = Client(host);
        PlaceOrderCommand command = await CommandAsync();
        CancellationToken ct = TestContext.Current.CancellationToken;

        HttpResponseMessage down = await client.PostAsJsonAsync("/v1/orders", command, ct);

        down.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await down.Content.ReadAsStringAsync(ct)).ShouldContain("order.pricing_unavailable");
        (await fixture.ScalarAsync<int>("SELECT Value = COUNT(*) FROM ordering.Orders")).ShouldBe(0);

        // Under the same id, which is what retrying a checkout means (§8.5).
        HttpResponseMessage placed = await client.PostAsJsonAsync("/v1/orders", command, ct);

        placed.StatusCode.ShouldBe(HttpStatusCode.OK);
        Guid id = await placed.Content.ReadFromJsonAsync<Guid>(ct);
        (await fixture.ScalarAsync<decimal>(
            "SELECT Value = DiscountAmount FROM ordering.OrderLines WHERE OrderId = {0}",
            id)).ShouldBe(3m);

        (await client.PostAsJsonAsync("/v1/orders", command, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        asked.InsideTransaction.ShouldBe([false, false], "twice and not a third time, as a replay asks nobody");
    }

    [Fact]
    public async Task A_retry_of_a_placed_order_whose_claim_is_gone_is_told_so_and_not_that_pricing_is_down()
    {
        Asked asked = new(downOn: 2);
        await using WebApplicationFactory<Program> host = Host(
            asked,
            services =>
            {
                services.RemoveAll<IIdempotencyStore>();
                services.AddSingleton<IIdempotencyStore, ForgottenClaims>();
            });
        using HttpClient client = Client(host);
        PlaceOrderCommand command = await CommandAsync();
        CancellationToken ct = TestContext.Current.CancellationToken;
        (await client.PostAsJsonAsync("/v1/orders", command, ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage retried = await client.PostAsJsonAsync("/v1/orders", command, ct);

        retried.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await retried.Content.ReadAsStringAsync(ct)).ShouldContain("command.already_committed");
        asked.InsideTransaction.Count.ShouldBe(1, "the marker answers before anybody is asked (§8.5)");
    }

    private WebApplicationFactory<Program> Host(Asked asked, Action<IServiceCollection>? more = null) =>
        fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IPricingStep>();
                services.AddSingleton(asked);
                services.AddScoped<IPricingStep, DownOnce>();
                more?.Invoke(services);
            }));

    private static HttpClient Client(WebApplicationFactory<Program> host)
    {
        HttpClient client = host.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, Guid.CreateVersion7().ToString());
        client.DefaultRequestHeaders.Add(TestAuthHandler.PermissionsHeader, OrderingPermissions.Write);
        return client;
    }

    private async Task<PlaceOrderCommand> CommandAsync()
    {
        Guid product = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            "INSERT INTO ordering.ProductPrices (ProductId, Currency, Amount, IsAvailable, UpdatedAt) " +
            "VALUES ({0}, {1}, {2}, 1, {3})",
            product,
            "EUR",
            10m,
            DateTimeOffset.UtcNow);

        return new PlaceOrderCommand(
            Guid.CreateVersion7(),
            [new PlaceOrderItem(product, 2m)],
            new AddressDto("1 Test Street", null, "Almaty", "050000", "KZ"),
            "EUR",
            Codes: ["SPRING"]);
    }

    private sealed class Asked(int downOn)
    {
        public int DownOn { get; } = downOn;

        public List<bool> InsideTransaction { get; } = [];
    }

    /// <summary>Every claim is free, as once the entry has expired and only the marker is left (§8.5).</summary>
    private sealed class ForgottenClaims : IIdempotencyStore
    {
        public Task<string?> TryClaimAsync(string key, TimeSpan lease, CancellationToken ct) =>
            Task.FromResult<string?>("claimed");

        public Task<IdempotencyEntry?> GetAsync(string key, CancellationToken ct) =>
            Task.FromResult<IdempotencyEntry?>(null);

        public Task CompleteAsync(
            string key,
            string claim,
            string payload,
            TimeSpan afterLease,
            CancellationToken ct) => Task.CompletedTask;

        public Task ReleaseAsync(string key, string claim, CancellationToken ct) => Task.CompletedTask;

        public Task<IReadOnlyCollection<string>> UnheldAsync(IReadOnlyCollection<string> keys, CancellationToken ct) =>
            Task.FromResult(keys);
    }

    private sealed class DownOnce(Asked asked, IUnitOfWork unitOfWork) : IPricingStep
    {
        public Task<Result<PricingAnswer>> QuoteAsync(PricingRequest request, CancellationToken ct)
        {
            asked.InsideTransaction.Add(unitOfWork.HasActiveTransaction);

            return Task.FromResult(
                asked.InsideTransaction.Count == asked.DownOn
                    ? Result.Failure<PricingAnswer>(OrderErrors.PricingUnavailable)
                    : Result.Success(
                        new PricingAnswer([], [new DiscountItem("promotion", Money.Of(3m, "EUR"))])));
        }
    }
}

/// <summary>The host's own call to the registration, with nothing behind it to reach.</summary>
public sealed class ExternalPricingRegistrationTests
{
    [Fact]
    public void A_host_in_external_mode_prices_through_the_pricing_service_inside_the_hierarchy()
    {
        using OrderingApiFactory unreachable = new(HostSmokeTests.UnreachableSql, HostSmokeTests.UnreachableRabbit);
        using WebApplicationFactory<Program> host = unreachable.WithWebHostBuilder(builder =>
            builder
                .UseSetting(PricingRegistration.ModeKey, nameof(PricingMode.External))
                .UseSetting(PricingRegistration.BaseUrlKey, "https://pricing.invalid/")
                .UseSetting(PricingRegistration.ApiKeyKey, "not-a-real-key"));
        using IServiceScope scope = host.Services.CreateScope();

        scope.ServiceProvider.GetRequiredService<IPricingStep>().ShouldBeOfType<HttpPricingStep>();

        // Off the built host, so this checks the registration rather than restating the constants (§9.7).
        HttpStandardResilienceOptions options = host.Services
            .GetRequiredService<IOptionsMonitor<HttpStandardResilienceOptions>>()
            .Get(ExternalPricingHop.ResilienceOptionsName);
        options.AttemptTimeout.Timeout.ShouldBe(ExternalPricingHop.AttemptTimeout);
        options.Retry.MaxRetryAttempts.ShouldBe(ExternalPricingHop.MaxRetryAttempts);
        options.Retry.MaxDelay.ShouldBe(ExternalPricingHop.MaxRetryDelay, "jitter makes the nominal delay no bound");
        options.TotalRequestTimeout.Timeout.ShouldBe(ExternalPricingHop.TotalRequestTimeout);

        TimeSpan worst = options.AttemptTimeout.Timeout * (options.Retry.MaxRetryAttempts + 1) +
            options.Retry.MaxDelay!.Value * options.Retry.MaxRetryAttempts;
        worst.ShouldBeLessThan(options.TotalRequestTimeout.Timeout, "or the total cancels the last retry");

        // §9.7's bands and its hierarchy, which bind this third party since a request waits on it (ADR-347).
        options.TotalRequestTimeout.Timeout.ShouldBeLessThan(Common.Web.ServiceOptions.OperationTimeout);
        options.AttemptTimeout.Timeout.ShouldBeInRange(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2));
        options.TotalRequestTimeout.Timeout.ShouldBeInRange(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(5));
    }
}
