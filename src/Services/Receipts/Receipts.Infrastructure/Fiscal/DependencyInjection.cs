using System.Net.Http.Headers;
using Common.Infrastructure.Validation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Receipts.Application.Fiscal;

namespace Receipts.Infrastructure.Fiscal;

/// <summary>Apart from <c>AddReceiptsInfrastructure</c>: the scheme rule needs the host's environment (ADR-055).
/// </summary>
public static class DependencyInjection
{
    // ApiKeyKey is the setting's name, never its value.
    public const string BaseUrlKey = $"{FiscalOptions.SectionName}:BaseUrl";
    public const string ApiKeyKey = $"{FiscalOptions.SectionName}:ApiKey";

    /// <summary>The fiscal channel's client and the worker that asks it (ADR-357).</summary>
    public static IServiceCollection AddFiscalChannel(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        Uri address = ReadAddress(configuration[BaseUrlKey], environment);

        // Required (§15.4): a host must not start and then ask a fiscal channel unauthenticated.
        string? apiKey = configuration[ApiKeyKey];
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException($"{ApiKeyKey} is not configured, and the fiscal channel needs a key.");

        services.AddOptions<FiscalOptions>().BindConfiguration(FiscalOptions.SectionName).ValidateOnStart();
        services.AddSingleton<IValidateOptions<FiscalOptions>, AnnotatedOptionsValidator<FiscalOptions>>();

        services
            .AddHttpClient<IFiscalChannel, HttpFiscalChannel>(
                FiscalHop.ClientName,
                http =>
                {
                    http.BaseAddress = address;
                    http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

                    // The body is read after the pipeline below has answered, so these two bound it.
                    http.Timeout = FiscalHop.TotalRequestTimeout;
                    http.MaxResponseContentBufferSize = FiscalHop.MaxAnswerBytes;
                })
            // A followed redirect would replay the receipt wherever it pointed and take that answer as issued.
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
            .AddStandardResilienceHandler(Budget);

        services.AddSingleton<FiscalMetrics>();
        services.AddSingleton<ReceiptClaims>();
        services.AddHostedService<ReceiptIssuer>();
        return services;
    }

    // What is left out is the library's own default, its jittered exponential backoff among it.
    private static void Budget(HttpStandardResilienceOptions options)
    {
        options.TotalRequestTimeout.Timeout = FiscalHop.TotalRequestTimeout;
        options.AttemptTimeout.Timeout = FiscalHop.AttemptTimeout;
        options.Retry.MaxRetryAttempts = FiscalHop.MaxRetryAttempts;
        options.Retry.Delay = FiscalHop.RetryDelay;
        options.Retry.MaxDelay = FiscalHop.MaxRetryDelay;

        // MaxDelay does not cap a Retry-After, so one long header would outlast the lease.
        options.Retry.ShouldRetryAfterHeader = false;
        options.CircuitBreaker.MinimumThroughput = FiscalHop.CircuitBreakerMinimumThroughput;
        options.CircuitBreaker.SamplingDuration = FiscalHop.CircuitBreakerSamplingDuration;
    }

    // No message echoes the configured value, since an address can carry user information.
    private static Uri ReadAddress(string? configured, IHostEnvironment environment)
    {
        if (!Uri.TryCreate(configured, UriKind.Absolute, out Uri? address) ||
            address.Scheme is not ("https" or "http"))
        {
            throw new InvalidOperationException($"{BaseUrlKey} is not configured as an absolute HTTP(S) address.");
        }

        // A credential would travel wherever the address is printed, and no request would keep the other two.
        if (address is not { UserInfo: "", Query: "", Fragment: "" })
        {
            throw new InvalidOperationException(
                $"{BaseUrlKey} carries user information, a query or a fragment; the credential is {ApiKeyKey} alone.");
        }

        // HTTPS outside Development, as for the identity provider: the key is a bearer credential.
        if (address.Scheme is "http" && !environment.IsDevelopment())
        {
            throw new InvalidOperationException(
                $"{BaseUrlKey} names plain HTTP outside Development; the key would travel in the clear.");
        }

        // A trailing slash, or a relative request would replace the base address's last segment.
        return new Uri(address.AbsoluteUri.TrimEnd('/') + "/");
    }
}
