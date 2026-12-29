using System.Net.Http.Headers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Ordering.Application.Orders.Pricing;
using Polly;

namespace Ordering.Infrastructure.Pricing;

/// <summary>Apart from <c>AddOrderingInfrastructure</c>: the scheme rule needs the host's environment (ADR-055).
/// </summary>
public static class DependencyInjection
{
    // ApiKeyKey is the setting's name, never its value.
    public const string ModeKey = $"{PricingOptions.SectionName}:{nameof(PricingOptions.Mode)}";
    public const string BaseUrlKey = $"{PricingOptions.SectionName}:BaseUrl";
    public const string ApiKeyKey = $"{PricingOptions.SectionName}:ApiKey";

    /// <summary>Puts a pricing service in the built-in rule's place where the deployment names one.</summary>
    public static IServiceCollection AddPricingStep(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        if (configuration.GetValue<PricingMode>(ModeKey) is not PricingMode.External)
            return services;

        Uri baseAddress = ReadBaseUrl(configuration, environment);

        // Required (§15.4): a host must not start and then ask a pricing service unauthenticated.
        string? apiKey = configuration[ApiKeyKey];
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException(
                $"{ApiKeyKey} is not configured. Ordering does not call a pricing service unauthenticated.");
        }

        services.RemoveAll<IPricingStep>();
        services.AddTransient<IPricingStep, HttpPricingStep>();
        Budget(services.AddHttpClient(ExternalPricingHop.ClientName), baseAddress, apiKey);
        Budget(
            services.AddHttpClient(ExternalPricingHop.VisitorClientName),
            baseAddress,
            apiKey,
            options => options.RateLimiter.DefaultRateLimiterOptions.PermitLimit =
                ExternalPricingHop.VisitorMaxConcurrentCalls);

        // ADR-352's other half: what was reserved, and the worker that ends it.
        services.AddSingleton<ReservationSignal>();
        services.AddSingleton<ReservationClaims>();
        services.AddScoped<IReservationLedger, ReservationLedger>();
        Budget(
            services.AddHttpClient<IReservationSettler, HttpReservationSettler>(
                ExternalPricingHop.SettlementClientName),
            baseAddress,
            apiKey,
            options =>
            {
                options.CircuitBreaker.MinimumThroughput = ExternalPricingHop.SettlementMinimumThroughput;
                options.CircuitBreaker.SamplingDuration = ExternalPricingHop.SettlementSamplingDuration;
            });
        services.AddHostedService<ReservationWorker>();

        return services;
    }

    private static void Budget(
        IHttpClientBuilder client,
        Uri baseAddress,
        string apiKey,
        Action<HttpStandardResilienceOptions>? own = null)
    {
        client.ConfigureHttpClient(http =>
        {
            http.BaseAddress = baseAddress;
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            // The body is read after the pipeline below has answered, so these two bound it.
            http.Timeout = ExternalPricingHop.TotalRequestTimeout;
            http.MaxResponseContentBufferSize = ExternalPricingHop.MaxAnswerBytes;
        });

        // A followed redirect would replay the destination wherever it pointed and take that answer as the price.
        client.ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });

        client.AddStandardResilienceHandler(options =>
        {
            options.TotalRequestTimeout.Timeout = ExternalPricingHop.TotalRequestTimeout;
            options.AttemptTimeout.Timeout = ExternalPricingHop.AttemptTimeout;
            options.Retry.MaxRetryAttempts = ExternalPricingHop.MaxRetryAttempts;
            options.Retry.BackoffType = DelayBackoffType.Exponential;
            options.Retry.UseJitter = true;
            options.Retry.Delay = ExternalPricingHop.RetryDelay;
            options.Retry.MaxDelay = ExternalPricingHop.MaxRetryDelay;

            // MaxDelay does not cap a Retry-After, so one long header would spend the budget a customer waits out.
            options.Retry.ShouldRetryAfterHeader = false;

            options.CircuitBreaker.FailureRatio = ExternalPricingHop.CircuitBreakerFailureRatio;
            options.CircuitBreaker.MinimumThroughput = ExternalPricingHop.CircuitBreakerMinimumThroughput;
            options.CircuitBreaker.BreakDuration = ExternalPricingHop.CircuitBreakerBreakDuration;
            own?.Invoke(options);
        });
    }

    // No message echoes the configured value, since an address can carry user information.
    private static Uri ReadBaseUrl(IConfiguration configuration, IHostEnvironment environment)
    {
        string? configured = configuration[BaseUrlKey];
        if (string.IsNullOrWhiteSpace(configured))
        {
            throw new InvalidOperationException(
                $"{BaseUrlKey} is not configured, and {ModeKey} is {nameof(PricingMode.External)}.");
        }

        if (!Uri.TryCreate(configured, UriKind.Absolute, out Uri? parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp))
        {
            throw new InvalidOperationException($"{BaseUrlKey} is not an absolute HTTP(S) address.");
        }

        // A credential would travel wherever the address is printed, and no request would keep the other two.
        if (parsed.UserInfo.Length > 0 || parsed.Query.Length > 0 || parsed.Fragment.Length > 0)
        {
            throw new InvalidOperationException(
                $"{BaseUrlKey} carries user information, a query or a fragment; the credential is {ApiKeyKey} alone.");
        }

        // HTTPS outside Development, as for the identity provider: the key is a bearer credential.
        if (!environment.IsDevelopment() && parsed.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException(
                $"{BaseUrlKey} names plain HTTP outside Development; the key would travel in the clear.");
        }

        // A trailing slash, or a relative request would replace the base address's last segment.
        return parsed.AbsoluteUri.EndsWith('/') ? parsed : new Uri(parsed.AbsoluteUri + "/");
    }
}
