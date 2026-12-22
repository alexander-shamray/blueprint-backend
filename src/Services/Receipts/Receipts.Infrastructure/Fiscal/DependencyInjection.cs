using System.Net.Http.Headers;
using Common.Domain;
using Common.Infrastructure.Validation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Receipts.Domain.Documents;

namespace Receipts.Infrastructure.Fiscal;

/// <summary>Apart from <c>AddReceiptsInfrastructure</c>: the scheme rule needs the host's environment (ADR-055).
/// </summary>
public static class DependencyInjection
{
    // ApiKeyKey is the setting's name, never its value.
    public const string BaseUrlKey = $"{FiscalOptions.SectionName}:BaseUrl";
    public const string ApiKeyKey = $"{FiscalOptions.SectionName}:ApiKey";

    /// <summary>Every fiscal channel but the default, which the two keys above are (ADR-363).</summary>
    public const string ChannelsKey = $"{FiscalOptions.SectionName}:Channels";

    /// <summary>A fiscal channel's name by payment channel (ADR-363).</summary>
    public const string ByPaymentChannelKey = $"{FiscalOptions.SectionName}:ByPaymentChannel";

    /// <summary>A means code by payment channel (ADR-363).</summary>
    public const string PaymentMeansKey = $"{FiscalOptions.SectionName}:PaymentMeans";

    /// <summary>The fiscal channels' clients and the worker that asks them (ADR-357).</summary>
    public static IServiceCollection AddFiscalChannel(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        HashSet<string> channels = new(StringComparer.Ordinal) { FiscalRoutes.Default };
        AddClient(services, configuration, environment, FiscalRoutes.Default, BaseUrlKey, ApiKeyKey);

        foreach (string name in configuration.GetSection(ChannelsKey).GetChildren().Select(child => child.Key))
        {
            // Not echoed: a refused name is whatever someone typed into configuration.
            if (!IsChannelName(name))
            {
                throw new InvalidOperationException(
                    $"{ChannelsKey} holds a name that is '{FiscalRoutes.Default}', which {BaseUrlKey} addresses, or " +
                    "is not ASCII letters, digits, '-' and '_', at most " +
                    $"{ReceiptLimits.MaxFiscalChannelNameLength} characters.");
            }

            channels.Add(name);
            AddClient(
                services,
                configuration,
                environment,
                name,
                $"{ChannelsKey}:{name}:BaseUrl",
                $"{ChannelsKey}:{name}:ApiKey");
        }

        services.AddSingleton(new FiscalRoutes(
            channels,
            ReadMap(configuration, ByPaymentChannelKey, channels.Contains, $"a channel under {ChannelsKey}"),
            ReadMap(configuration, PaymentMeansKey, OpenCode.Is, "a code of lower-case letters, digits and hyphens")));
        services.AddSingleton<FiscalChannels>();

        services.AddOptions<FiscalOptions>().BindConfiguration(FiscalOptions.SectionName).ValidateOnStart();
        services.AddSingleton<IValidateOptions<FiscalOptions>, AnnotatedOptionsValidator<FiscalOptions>>();

        services.AddSingleton<FiscalMetrics>();
        services.AddSingleton<ReceiptClaims>();
        services.AddHostedService<ReceiptIssuer>();
        return services;
    }

    private static void AddClient(
        IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment,
        string channel,
        string baseUrlKey,
        string apiKeyKey)
    {
        Uri address = ReadAddress(configuration[baseUrlKey], baseUrlKey, apiKeyKey, environment);

        // Required (§15.4): a host must not start and then ask a fiscal channel unauthenticated.
        string? apiKey = configuration[apiKeyKey];
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException($"{apiKeyKey} is not configured, and the fiscal channel needs a key.");

        services
            .AddHttpClient(
                FiscalHop.ClientFor(channel),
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
    }

    private static bool IsChannelName(string name) =>
        name.Length is > 0 and <= ReceiptLimits.MaxFiscalChannelNameLength &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') &&
        !name.Equals(FiscalRoutes.Default, StringComparison.OrdinalIgnoreCase);

    // By payment channel, whose name is a configuration key here and so has no case.
    private static Dictionary<string, string> ReadMap(
        IConfiguration configuration,
        string section,
        Func<string, bool> admits,
        string wanted)
    {
        Dictionary<string, string> map = new(StringComparer.OrdinalIgnoreCase);
        foreach (IConfigurationSection entry in configuration.GetSection(section).GetChildren())
        {
            if (entry.Value is not { } value || !admits(value))
                throw new InvalidOperationException($"{entry.Path} does not name {wanted}.");

            map.Add(entry.Key, value);
        }

        return map;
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
    private static Uri ReadAddress(
        string? configured,
        string baseUrlKey,
        string apiKeyKey,
        IHostEnvironment environment)
    {
        if (!Uri.TryCreate(configured, UriKind.Absolute, out Uri? address) ||
            address.Scheme is not ("https" or "http"))
        {
            throw new InvalidOperationException($"{baseUrlKey} is not configured as an absolute HTTP(S) address.");
        }

        // A credential would travel wherever the address is printed, and no request would keep the other two.
        if (address is not { UserInfo: "", Query: "", Fragment: "" })
        {
            throw new InvalidOperationException(
                $"{baseUrlKey} carries user information, a query or a fragment; the credential is {apiKeyKey} alone.");
        }

        // HTTPS outside Development, as for the identity provider: the key is a bearer credential.
        if (address.Scheme is "http" && !environment.IsDevelopment())
        {
            throw new InvalidOperationException(
                $"{baseUrlKey} names plain HTTP outside Development; the key would travel in the clear.");
        }

        // A trailing slash, or a relative request would replace the base address's last segment.
        return new Uri(address.AbsoluteUri.TrimEnd('/') + "/");
    }
}
