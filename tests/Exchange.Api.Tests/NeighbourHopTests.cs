using System.Net;
using Common.Infrastructure.Identity;
using Common.Web;
using Exchange.Application.Neighbours;
using Exchange.Infrastructure.Erp;
using Exchange.Infrastructure.Neighbours;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;
using Registration = Exchange.Infrastructure.Erp.DependencyInjection;

namespace Exchange.Api.Tests;

/// <summary>§12.1's outbound hop for the two imports: the hierarchy as built, and the credential inside the retry.
/// </summary>
public sealed class NeighbourHopTests
{
    [Theory]
    [InlineData(NeighbourHop.CatalogClient)]
    [InlineData(NeighbourHop.InventoryClient)]
    public void The_client_is_built_on_the_hops_own_figures(string client)
    {
        using ServiceProvider host = Compose(new StubHandler(_ => (HttpStatusCode.OK, "{}")), new CountingTokens());

        // The name the package gives a client's standard pipeline.
        HttpStandardResilienceOptions built = host
            .GetRequiredService<IOptionsMonitor<HttpStandardResilienceOptions>>()
            .Get($"{client}-standard");

        built.AttemptTimeout.Timeout.ShouldBe(NeighbourHop.AttemptTimeout);
        built.TotalRequestTimeout.Timeout.ShouldBe(NeighbourHop.TotalRequestTimeout);
        built.Retry.MaxRetryAttempts.ShouldBe(NeighbourHop.MaxRetryAttempts);
        built.Retry.MaxDelay.ShouldBe(NeighbourHop.MaxRetryDelay);
        built.Retry.ShouldRetryAfterHeader.ShouldBeFalse();
        built.CircuitBreaker.MinimumThroughput.ShouldBe(NeighbourHop.CircuitBreakerMinimumThroughput);
        built.CircuitBreaker.SamplingDuration.ShouldBe(NeighbourHop.CircuitBreakerSamplingDuration);
    }

    [Fact]
    public void Every_attempt_and_every_bounded_delay_fit_inside_the_total_and_outlast_the_callee()
    {
        TimeSpan worst = NeighbourHop.AttemptTimeout * (NeighbourHop.MaxRetryAttempts + 1) +
            NeighbourHop.MaxRetryDelay * NeighbourHop.MaxRetryAttempts;

        worst.ShouldBeLessThan(NeighbourHop.TotalRequestTimeout);
        NeighbourHop.AttemptTimeout.ShouldBeGreaterThan(ServiceOptions.OperationTimeout);
        NeighbourHop.CircuitBreakerSamplingDuration.ShouldBeGreaterThanOrEqualTo(NeighbourHop.AttemptTimeout * 2);
    }

    [Fact]
    public async Task A_retried_attempt_asks_for_its_token_again()
    {
        List<string?> sent = [];
        StubHandler stub = new(request =>
        {
            sent.Add(request.Headers.Authorization?.Parameter);

            return sent.Count == 1 ? (HttpStatusCode.ServiceUnavailable, "") : (HttpStatusCode.NotFound, "{}");
        });
        using ServiceProvider host = Compose(stub, new CountingTokens());

        (await host.GetRequiredService<ICatalogImports>()
            .FindProductAsync("A", TestContext.Current.CancellationToken)).ShouldBeNull();

        sent.ShouldBe(["token-1", "token-2"], "outside the pipeline the handler would send the first one twice");
    }

    private static ServiceProvider Compose(StubHandler stub, ITokenCache tokens)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [Registration.ModeKey] = Registration.Http,
                [Registration.BaseUrlKey] = "http://erp.invalid",
                [Registration.ApiKeyKey] = "not-a-real-key",
                [Registration.SellerKey] = Guid.CreateVersion7().ToString(),
                [Registration.CatalogBaseUrlKey] = "http://catalog.invalid",
                [Registration.InventoryBaseUrlKey] = "http://inventory.invalid"
            })
            .Build();

        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton(configuration);
        services.AddErpExchange(configuration, new HostingEnvironment { EnvironmentName = Environments.Development });
        services.AddTransient<ClientCredentialsHandler>();
        services.AddSingleton(tokens);
        services.AddSingleton(Options.Create(new ServiceIdentityOptions
        {
            ClientId = "exchange-api",
            ClientSecret = "",
            Scope = "commerce-api"
        }));

        // The last primary handler configured is the one built.
        services.AddHttpClient(NeighbourHop.CatalogClient).ConfigurePrimaryHttpMessageHandler(() => stub);

        return services.BuildServiceProvider();
    }

    private sealed class CountingTokens : ITokenCache
    {
        private int _asked;

        public Task<string> GetAsync(string scope, CancellationToken ct) => Task.FromResult($"token-{++_asked}");

        public void Evict(string scope, string token)
        {
        }
    }
}
