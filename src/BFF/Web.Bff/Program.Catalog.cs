// Removed with: Catalog
using Catalog.Pricing.V1;
using Common.Infrastructure.Identity;
using Common.Web;
using FluentValidation;
using Polly;
using Web.Bff;
using Web.Bff.Assistant;
using Web.Bff.Endpoints;

// The pricing hop to Catalog, the quote it prices and the assistant's tools over it (§9.7, ADR-151).
public partial class Program
{
    static partial void AddCatalog(IServiceCollection services)
    {
        // A local rather than one chain, because AddStandardResilienceHandler returns a different builder (§9.7).
        IHttpClientBuilder pricing = services
            .AddGrpcClient<Pricing.PricingClient>(PricingHop.ClientName, o => o.Address = PricingHop.Address);

        // Resilience first, so it sits outermost and the credential handler inside runs once per attempt (§9.7).
        pricing
            .AddStandardResilienceHandler(options =>
            {
                options.TotalRequestTimeout.Timeout = PricingHop.TotalRequestTimeout;

                options.Retry.MaxRetryAttempts = PricingHop.MaxRetryAttempts;
                options.Retry.BackoffType = DelayBackoffType.Exponential;
                options.Retry.UseJitter = true;
                options.Retry.Delay = PricingHop.RetryDelay;

                options.Retry.MaxDelay = PricingHop.MaxRetryDelay;

                options.AttemptTimeout.Timeout = PricingHop.AttemptTimeout;

                options.CircuitBreaker.FailureRatio = PricingHop.CircuitBreakerFailureRatio;
                options.CircuitBreaker.MinimumThroughput = PricingHop.CircuitBreakerMinimumThroughput;
                options.CircuitBreaker.BreakDuration = PricingHop.CircuitBreakerBreakDuration;

                // SamplingDuration keeps its default, apart from the break: a closing breaker starts a fresh window
                // (§9.7).
            });

        // Registered after resilience, so it sits inside it (§11.5).
        pricing.AddHttpMessageHandler<ClientCredentialsHandler>();
        pricing.AddHttpMessageHandler<CorrelationIdHandler>();

        // §6.4's validator; with no handler pipeline in this host, the endpoint calls it itself.
        services.AddSingleton<IValidator<QuoteRequest>, QuoteRequestValidator>();

        services.AddCustomerTools<ProductTools>();
    }

    static partial void MapCatalog(WebApplication app) => app.MapCheckoutEndpoints();
}
