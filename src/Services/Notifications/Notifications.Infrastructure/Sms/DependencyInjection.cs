using System.Net;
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

    /// <summary>Registers the channel where an address is named; with none, no SMS notice is written.</summary>
    public static IServiceCollection AddSmsChannel(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        Uri? baseAddress = BaseUrl(configuration, environment);
        string? apiKey = configuration[ApiKeyKey];

        // Half a setting is a typo, and starting without the channel would hide it (§15.4).
        if (baseAddress is null != string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException(
                $"{BaseUrlKey} and {ApiKeyKey} are set together or not at all; one of them is missing.");
        }

        services.AddSingleton<SmsMetrics>();
        services.AddSingleton<SmsBreaker>();

        // A push notice only once an app is named (ADR-117), and an SMS one only once a provider is (ADR-269).
        services.AddSingleton(sp => new DeliveryChannels(
            push: sp.GetRequiredService<IOptions<PushOptions>>().Value.Apps.Count > 0,
            sms: baseAddress is not null));

        if (baseAddress is null)
            return services;

        services.AddTransient<SmsAttempts>();

        IHttpClientBuilder client = services.AddHttpClient<ISmsChannel, HttpSmsChannel>(
            SmsHop.ClientName,
            http =>
            {
                http.BaseAddress = baseAddress;
                http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            });

        // A followed redirect would replay the number wherever it pointed and take that answer as the send's.
        client.ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });

        client.AddStandardResilienceHandler().Configure((HttpStandardResilienceOptions options, IServiceProvider sp) =>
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

            // Every status but the protocol's two answers, a refused key included: a provider refusing all is met
            // once a window, as the relay's breaker has it.
            options.CircuitBreaker.ShouldHandle = args => ValueTask.FromResult(
                HttpClientResiliencePredicates.IsTransient(args.Outcome) ||
                args.Outcome.Result?.StatusCode is
                    not (null or HttpStatusCode.Accepted or HttpStatusCode.UnprocessableEntity));
            sp.GetRequiredService<SmsBreaker>().Park.Follow(options.CircuitBreaker);

            // The one place an attempt timeout is distinguishable from the caller cancelling.
            SmsMetrics metrics = sp.GetRequiredService<SmsMetrics>();
            options.AttemptTimeout.OnTimeout = _ =>
            {
                metrics.Unavailable(SmsFault.Transient);
                return ValueTask.CompletedTask;
            };
        });

        // Added after the pipeline, so it is inside it and sees every attempt.
        client.AddHttpMessageHandler<SmsAttempts>();

        return services;
    }

    // No message echoes the configured value, since an address can carry user information.
    private static Uri? BaseUrl(IConfiguration configuration, IHostEnvironment environment)
    {
        string? configured = configuration[BaseUrlKey];

        if (string.IsNullOrWhiteSpace(configured))
            return null;

        if (!Uri.TryCreate(configured, UriKind.Absolute, out Uri? parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp))
        {
            throw new InvalidOperationException($"{BaseUrlKey} is not an absolute HTTP(S) address.");
        }

        if (parsed.UserInfo.Length > 0 || parsed.Query.Length > 0 || parsed.Fragment.Length > 0)
        {
            throw new InvalidOperationException(
                $"{BaseUrlKey} carries user information, a query or a fragment; the credential is {ApiKeyKey} alone.");
        }

        // HTTPS outside Development, as for the contact read: the body is a customer's number, the key a credential.
        if (!environment.IsDevelopment() && parsed.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException(
                $"{BaseUrlKey} is plain HTTP outside Development; the provider's key and every number would travel " +
                "in the clear.");
        }

        // A trailing slash, or a relative request would replace the base address's last segment.
        return parsed.AbsoluteUri.EndsWith('/') ? parsed : new Uri(parsed.AbsoluteUri + "/");
    }
}
