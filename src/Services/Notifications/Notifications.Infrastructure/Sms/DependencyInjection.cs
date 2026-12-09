using System.Net.Http.Headers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Notifications.Application.Delivery;
using Notifications.Application.Sms;
using Notifications.Infrastructure.Push;
using Polly;

namespace Notifications.Infrastructure.Sms;

/// <summary>The SMS provider's registration, beside the layer's, as its rule needs the host (ADR-055).</summary>
public static class DependencyInjection
{
    // ApiKeyKey is the setting's name, never its value.
    private const string Section = "Sms";
    public const string BaseUrlKey = $"{Section}:BaseUrl";
    public const string ApiKeyKey = $"{Section}:ApiKey";

    /// <summary>The second provider's pair, set with the first's and never alone (ADR-295).</summary>
    public const string FallbackBaseUrlKey = $"{Section}:Fallback:BaseUrl";

    public const string FallbackApiKeyKey = $"{Section}:Fallback:ApiKey";

    /// <summary>Registers the channel where an address is named; with none, no SMS notice is written.</summary>
    public static IServiceCollection AddSmsChannel(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        Uri? baseAddress = Address(configuration, environment, BaseUrlKey, ApiKeyKey);
        Uri? fallbackAddress = Address(configuration, environment, FallbackBaseUrlKey, FallbackApiKeyKey);

        // A second provider with no first would never be asked, and the first again would answer as it did (ADR-295).
        if (fallbackAddress is not null && (baseAddress is null || fallbackAddress == baseAddress))
        {
            throw new InvalidOperationException(
                $"{FallbackBaseUrlKey} names a second SMS provider, and {BaseUrlKey} names no first or the same one.");
        }

        services.AddSingleton<SmsMetrics>();
        services.AddSingleton<SmsBreaker>();

        // A push notice only once an app is named (ADR-117), and an SMS one only once a provider is (ADR-270).
        services.AddSingleton(sp => new DeliveryChannels(
            push: sp.GetRequiredService<IOptions<PushOptions>>().Value.Apps.Count > 0,
            sms: baseAddress is not null));

        if (baseAddress is null)
            return services;

        services.AddTransient<ISmsChannel>(sp => Provider(sp, SmsHop.ClientName, SmsMetrics.Primary));
        AddProvider(services, SmsHop.ClientName, baseAddress, configuration[ApiKeyKey]!, SmsMetrics.Primary);

        if (fallbackAddress is not null)
        {
            services.AddKeyedTransient<ISmsChannel>(
                SmsHop.FallbackClientName,
                (sp, _) => Provider(sp, SmsHop.FallbackClientName, SmsMetrics.Fallback));
            AddProvider(
                services,
                SmsHop.FallbackClientName,
                fallbackAddress,
                configuration[FallbackApiKeyKey]!,
                SmsMetrics.Fallback);
        }

        return services;
    }

    private static HttpSmsChannel Provider(IServiceProvider sp, string client, string provider) =>
        new(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient(client),
            sp.GetRequiredService<SmsMetrics>(),
            provider);

    // One provider's client: the same budget and the same answers under each, and a breaker of its own.
    private static void AddProvider(
        IServiceCollection services,
        string client,
        Uri baseAddress,
        string apiKey,
        string provider)
    {
        IHttpClientBuilder builder = services.AddHttpClient(
            client,
            http =>
            {
                http.BaseAddress = baseAddress;
                http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            });

        // A followed redirect would replay the number wherever it pointed and take that answer as the send's.
        builder.ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });

        builder.AddStandardResilienceHandler().Configure((HttpStandardResilienceOptions options, IServiceProvider sp) =>
        {
            options.TotalRequestTimeout.Timeout = SmsHop.TotalRequestTimeout;
            options.AttemptTimeout.Timeout = SmsHop.AttemptTimeout;
            options.Retry.MaxRetryAttempts = SmsHop.MaxRetryAttempts;
            options.Retry.BackoffType = DelayBackoffType.Exponential;
            options.Retry.UseJitter = true;
            options.Retry.Delay = SmsHop.RetryDelay;
            options.Retry.MaxDelay = SmsHop.MaxRetryDelay;

            // MaxDelay does not cap a Retry-After, so one long header would spend the budget SmsHop counts on.
            options.Retry.ShouldRetryAfterHeader = false;

            options.CircuitBreaker.FailureRatio = SmsHop.CircuitBreakerFailureRatio;
            options.CircuitBreaker.MinimumThroughput = SmsHop.CircuitBreakerMinimumThroughput;
            options.CircuitBreaker.SamplingDuration = SmsHop.CircuitBreakerSamplingDuration;
            options.CircuitBreaker.BreakDuration = SmsHop.CircuitBreakerBreakDuration;

            // Every status but the protocol's answers, a refused key included: a provider refusing all is met once a
            // window, as the relay's breaker has it.
            options.CircuitBreaker.ShouldHandle = args => ValueTask.FromResult(
                HttpClientResiliencePredicates.IsTransient(args.Outcome) ||
                (args.Outcome.Result is { } answer && !SmsHop.IsAnswer(answer)));
            SmsBreaker breakers = sp.GetRequiredService<SmsBreaker>();
            (provider == SmsMetrics.Fallback ? breakers.Fallback : breakers.Park).Follow(options.CircuitBreaker);

            // The one place an attempt timeout is distinguishable from the caller cancelling.
            SmsMetrics metrics = sp.GetRequiredService<SmsMetrics>();
            options.AttemptTimeout.OnTimeout = _ =>
            {
                metrics.Unavailable(SmsFault.Transient, provider);
                return ValueTask.CompletedTask;
            };
        });

        // Added after the pipeline, so it is inside it and sees every attempt.
        builder.AddHttpMessageHandler(sp => new SmsAttempts(sp.GetRequiredService<SmsMetrics>(), provider));
    }

    // Half a pair is a typo, and starting without the provider would hide it (§15.4).
    private static Uri? Address(
        IConfiguration configuration,
        IHostEnvironment environment,
        string urlKey,
        string apiKey)
    {
        Uri? address = BaseUrl(configuration[urlKey], environment, urlKey, apiKey);

        if (address is null != string.IsNullOrWhiteSpace(configuration[apiKey]))
        {
            throw new InvalidOperationException(
                $"{urlKey} and {apiKey} are set together or not at all; one of them is missing.");
        }

        return address;
    }

    // No message echoes the configured value, since an address can carry user information.
    private static Uri? BaseUrl(string? configured, IHostEnvironment environment, string urlKey, string apiKey)
    {
        if (string.IsNullOrWhiteSpace(configured))
            return null;

        if (!Uri.TryCreate(configured, UriKind.Absolute, out Uri? parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp))
        {
            throw new InvalidOperationException($"{urlKey} is not an absolute HTTP(S) address.");
        }

        if (parsed.UserInfo.Length > 0 || parsed.Query.Length > 0 || parsed.Fragment.Length > 0)
        {
            throw new InvalidOperationException(
                $"{urlKey} carries user information, a query or a fragment; the credential is {apiKey} alone.");
        }

        // HTTPS outside Development, as for the contact read: the body is a customer's number, the key a credential.
        if (!environment.IsDevelopment() && parsed.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException(
                $"{urlKey} is plain HTTP outside Development; the provider's key and every number would travel " +
                "in the clear.");
        }

        // A trailing slash, or a relative request would replace the base address's last segment.
        return parsed.AbsoluteUri.EndsWith('/') ? parsed : new Uri(parsed.AbsoluteUri + "/");
    }
}
