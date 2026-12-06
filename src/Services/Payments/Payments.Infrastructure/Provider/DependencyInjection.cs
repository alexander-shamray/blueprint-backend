using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Payments.Application.Provider;
using Polly;

namespace Payments.Infrastructure.Provider;

/// <summary>Apart from <c>AddPaymentsInfrastructure</c>: the scheme rule needs the host's environment.</summary>
public static class DependencyInjection
{
    private const string Section = "Payments";
    private const string RetiredSection = "PaymentProvider";

    public const string DefaultChannelKey = $"{Section}:DefaultChannel";
    public const string ChannelsKey = $"{Section}:Channels";

    public static string BaseUrlKey(string channel) => $"{ChannelsKey}:{channel}:BaseUrl";

    // The setting's name, never its value.
    public static string ApiKeyKey(string channel) => $"{ChannelsKey}:{channel}:ApiKey";

    // The setting's name, never its value.
    public static string NotificationSecretKey(string channel) => $"{ChannelsKey}:{channel}:NotificationSecret";

    // The setting's name, never its value.
    public static string NotificationSecretPreviousKey(string channel) =>
        $"{ChannelsKey}:{channel}:NotificationSecretPrevious";

    public static string ReturnUrlKey(string channel) => $"{ChannelsKey}:{channel}:ReturnUrl";

    public static string DescriptionKey(string channel) => $"{ChannelsKey}:{channel}:Description";

    public static string LocaleKey(string channel) => $"{ChannelsKey}:{channel}:Locale";

    internal static string ClientName(string channel) => $"payment-channel:{channel}";

    /// <param name="coverageCheck">False for the worker: one host's report of a dropped channel is enough.</param>
    public static IServiceCollection AddPaymentChannels(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment,
        bool coverageCheck = true)
    {
        // Eager: a host that cannot name its providers does not start.
        if (configuration.GetSection(RetiredSection).Exists())
        {
            throw new InvalidOperationException(
                $"{RetiredSection} is no longer read, and payments opened under it name the channel 'default'. " +
                $"Configure {BaseUrlKey("default")}, " +
                $"{ApiKeyKey("default")} and {DefaultChannelKey} (ADR-234).");
        }

        string[] names = [.. configuration.GetSection(ChannelsKey).GetChildren().Select(child => child.Key)];
        if (names.Length == 0)
            throw new InvalidOperationException($"{ChannelsKey} names no channel. Payments cannot reach a provider.");

        Dictionary<string, PaymentChannelSettings> channels = new(StringComparer.Ordinal);
        foreach (string name in names)
        {
            // Not echoed: a refused name is whatever someone typed into configuration.
            if (!IsChannelName(name))
            {
                throw new InvalidOperationException(
                    $"{ChannelsKey} holds a channel name that is not ASCII letters, digits, '-' and '_', " +
                    $"at most {ProviderLimits.MaxChannelNameLength} characters.");
            }

            channels.Add(name, Read(configuration, environment, name));
        }

        string? chosen = configuration[DefaultChannelKey];
        if (string.IsNullOrWhiteSpace(chosen) || !channels.ContainsKey(chosen))
            throw new InvalidOperationException($"{DefaultChannelKey} does not name a channel under {ChannelsKey}.");

        services.AddSingleton<ProviderMetrics>();
        services.AddSingleton(new PaymentChannelsSettings(chosen, channels));
        services.AddSingleton<IPaymentChannels, PaymentChannels>();

        // What configuration alone cannot see: a channel an open payment names and this host dropped.
        if (coverageCheck)
            services.AddHostedService<ChannelCoverageCheck>();

        foreach (PaymentChannelSettings channel in channels.Values)
            AddClient(services, channel);

        return services;
    }

    // Narrower than ADR-212's path segment, which it must also be: the name is a metric tag and a client's name too.
    private static bool IsChannelName(string name) =>
        name.Length is > 0 and <= ProviderLimits.MaxChannelNameLength &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static PaymentChannelSettings Read(IConfiguration configuration, IHostEnvironment environment, string name)
    {
        string baseUrlKey = BaseUrlKey(name);
        string apiKeyKey = ApiKeyKey(name);

        string? configured = configuration[baseUrlKey];
        if (string.IsNullOrWhiteSpace(configured))
            throw new InvalidOperationException($"{baseUrlKey} is not configured. Payments cannot reach a provider.");

        // No message echoes the configured value, since an address can carry user information.
        if (!Uri.TryCreate(configured, UriKind.Absolute, out Uri? parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp))
        {
            throw new InvalidOperationException($"{baseUrlKey} is not an absolute HTTP(S) address.");
        }

        // The key is the credential; one in the address would travel wherever the address is printed.
        if (parsed.UserInfo.Length > 0)
        {
            throw new InvalidOperationException(
                $"{baseUrlKey} carries user information; the provider's credential is {apiKeyKey} alone.");
        }

        // A relative request keeps the address's path but drops its query and fragment.
        if (parsed.Query.Length > 0 || parsed.Fragment.Length > 0)
        {
            throw new InvalidOperationException(
                $"{baseUrlKey} carries a query or fragment, which no request to the provider would keep.");
        }

        // HTTPS outside Development, as for the identity provider: the key is a bearer credential.
        if (!environment.IsDevelopment() && parsed.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException(
                $"{baseUrlKey} names {parsed.Host} over plain HTTP outside Development; " +
                "the provider key would travel in the clear.");
        }

        // A trailing slash, or a relative request would replace the base address's last segment.
        Uri baseAddress = parsed.AbsoluteUri.EndsWith('/') ? parsed : new Uri(parsed.AbsoluteUri + "/");

        // Required (§15.4): a host must not start and then call a provider unauthenticated.
        string? apiKey = configuration[apiKeyKey];
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException(
                $"{apiKeyKey} is not configured. Payments does not call a provider unauthenticated.");
        }

        return new PaymentChannelSettings(
            name,
            baseAddress,
            apiKey,
            Optional(configuration[NotificationSecretKey(name)]),
            Optional(configuration[ReturnUrlKey(name)]),
            Optional(configuration[DescriptionKey(name)]),
            Optional(configuration[LocaleKey(name)]),
            Optional(configuration[NotificationSecretPreviousKey(name)]));
    }

    private static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    // One pipeline per channel: one provider's outage opens its own circuit and no other's.
    private static void AddClient(IServiceCollection services, PaymentChannelSettings channel)
    {
        IHttpClientBuilder client = services.AddHttpClient(ClientName(channel.Name), http =>
        {
            http.BaseAddress = channel.BaseAddress;
            http.DefaultRequestHeaders.Authorization = new("Bearer", channel.ApiKey);
        });

        // A followed redirect would replay the payer and amount wherever it pointed and take that as the verdict.
        client.ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });

        // Added after the pipeline, the counter is inside it and sees every attempt.
        client.AddStandardResilienceHandler().Configure((HttpStandardResilienceOptions options, IServiceProvider sp) =>
        {
            options.TotalRequestTimeout.Timeout = ProviderHop.TotalRequestTimeout;
            options.AttemptTimeout.Timeout = ProviderHop.AttemptTimeout;
            options.Retry.MaxRetryAttempts = ProviderHop.MaxRetryAttempts;
            options.Retry.BackoffType = DelayBackoffType.Exponential;
            options.Retry.UseJitter = true;
            options.Retry.Delay = ProviderHop.RetryDelay;
            options.Retry.MaxDelay = ProviderHop.MaxRetryDelay;

            options.CircuitBreaker.FailureRatio = ProviderHop.CircuitBreakerFailureRatio;
            options.CircuitBreaker.MinimumThroughput = ProviderHop.CircuitBreakerMinimumThroughput;
            options.CircuitBreaker.SamplingDuration = ProviderHop.CircuitBreakerSamplingDuration;
            options.CircuitBreaker.BreakDuration = ProviderHop.CircuitBreakerBreakDuration;

            // A refused key refuses every call on the channel as an outage does, so its messages wait too (ADR-247).
            options.CircuitBreaker.ShouldHandle = args => ValueTask.FromResult(
                HttpClientResiliencePredicates.IsTransient(args.Outcome) ||
                args.Outcome.Result?.StatusCode == HttpStatusCode.Unauthorized);

            // MaxDelay does not cap a Retry-After, so one long header would spend the budget ProviderHop counts on.
            options.Retry.ShouldRetryAfterHeader = false;

            // The one place an attempt timeout is distinguishable from the caller cancelling.
            ProviderMetrics metrics = sp.GetRequiredService<ProviderMetrics>();
            options.AttemptTimeout.OnTimeout = _ =>
            {
                metrics.Unavailable(channel.Name);
                return ValueTask.CompletedTask;
            };
        });
        client.AddHttpMessageHandler(sp =>
            new ProviderAttemptCounter(sp.GetRequiredService<ProviderMetrics>(), channel.Name));

        // Inside the counter, so a body that breaks off or runs over is a counted, retried attempt.
        client.AddHttpMessageHandler(() => new ProviderAnswerBuffer());
    }
}
