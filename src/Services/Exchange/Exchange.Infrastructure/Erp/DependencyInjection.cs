using System.Net.Http.Headers;
using Common.Infrastructure.Identity;
using Common.Infrastructure.Validation;
using Exchange.Application.Connector;
using Exchange.Application.Flows;
using Exchange.Application.Neighbours;
using Exchange.Infrastructure.Export;
using Exchange.Infrastructure.Import;
using Exchange.Infrastructure.Neighbours;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;

namespace Exchange.Infrastructure.Erp;

/// <summary>Apart from <c>AddExchangeInfrastructure</c>: the scheme rule needs the host's environment (ADR-055).
/// </summary>
public static class DependencyInjection
{
    private const string Section = "Exchange";

    // ApiKeyKey is the setting's name, never its value.
    public const string ModeKey = $"{Section}:Mode";
    public const string BaseUrlKey = $"{Section}:BaseUrl";
    public const string ApiKeyKey = $"{Section}:ApiKey";
    public const string SellerKey = $"{Section}:Seller";
    public const string CatalogBaseUrlKey = $"{Section}:Catalog:BaseUrl";
    public const string InventoryBaseUrlKey = $"{Section}:Inventory:BaseUrl";

    /// <summary>The mode in which a connector is named; <see cref="Off"/> is the default (ADR-368).</summary>
    public const string Http = "Http";

    public const string Off = "Off";

    /// <summary>The connector, the two neighbours and the two workers, where the deployment names an ERP.</summary>
    /// <returns>Whether it does, and so whether the host needs a client credential (§11.5).</returns>
    public static bool AddErpExchange(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        // Compared exactly, and anything else refused: a misspelt mode would otherwise read as off, in silence.
        bool on = configuration[ModeKey] switch
        {
            null or "" or Off => false,
            Http => true,
            _ => throw new InvalidOperationException($"{ModeKey} is neither '{Off}' nor '{Http}'.")
        };
        services.AddSingleton(new ExchangeSwitch(on));
        if (!on)
            return false;

        if (!Guid.TryParse(configuration[SellerKey], out Guid seller) || seller == Guid.Empty)
        {
            throw new InvalidOperationException(
                $"{SellerKey} is not a seller's id, and an imported product has to be somebody's (ADR-362).");
        }

        services.AddSingleton(new ImportSeller(seller));
        AddConnector(services, configuration, environment);
        AddNeighbour<ICatalogImports, HttpCatalogImports>(
            services,
            NeighbourHop.CatalogClient,
            configuration,
            CatalogBaseUrlKey);
        AddNeighbour<IStockImports, HttpStockImports>(
            services,
            NeighbourHop.InventoryClient,
            configuration,
            InventoryBaseUrlKey);

        services.AddOptions<ImportOptions>().BindConfiguration(ImportOptions.SectionName).ValidateOnStart();
        services.AddSingleton<IValidateOptions<ImportOptions>, AnnotatedOptionsValidator<ImportOptions>>();
        services.AddScoped<ImportState>();
        services.AddScoped<CataloguePages>();
        services.AddScoped<StockPages>();
        services.AddScoped<ImportCycle>();
        services.AddHostedService<ImportWorker>();

        services.AddScoped<ExportState>();
        services.AddSingleton<SaleTurns>();
        services.AddSingleton<ExportCycle>();
        services.AddHostedService<ExportWorker>();
        return true;
    }

    private static void AddConnector(
        IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        Uri address = ReadAddress(configuration, BaseUrlKey);

        // HTTPS outside Development, as for the identity provider: the key is a bearer credential.
        if (address.Scheme is "http" && !environment.IsDevelopment())
        {
            throw new InvalidOperationException(
                $"{BaseUrlKey} names plain HTTP outside Development; the key would travel in the clear.");
        }

        // Required (§15.4): a host must not start and then ask a connector unauthenticated.
        string? apiKey = configuration[ApiKeyKey];
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException($"{ApiKeyKey} is not configured, and the connector needs a key.");

        IHttpClientBuilder builder = services.AddHttpClient<IErpConnector, HttpErpConnector>(
            ErpHop.ClientName,
            http =>
            {
                http.BaseAddress = address;
                http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

                // The body is read after the pipeline below has answered, so these two bound it.
                http.Timeout = ErpHop.TotalRequestTimeout;
                http.MaxResponseContentBufferSize = ErpHop.MaxAnswerBytes;
            });

        // A followed redirect would read another system's answer as the ERP's.
        builder.ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });

        IHttpStandardResiliencePipelineBuilder pipeline = builder.AddStandardResilienceHandler(options =>
        {
            options.TotalRequestTimeout.Timeout = ErpHop.TotalRequestTimeout;
            options.AttemptTimeout.Timeout = ErpHop.AttemptTimeout;
            options.Retry.MaxRetryAttempts = ErpHop.MaxRetryAttempts;
            options.Retry.Delay = ErpHop.RetryDelay;
            options.Retry.MaxDelay = ErpHop.MaxRetryDelay;
            options.CircuitBreaker.MinimumThroughput = ErpHop.CircuitBreakerMinimumThroughput;
            options.CircuitBreaker.SamplingDuration = ErpHop.CircuitBreakerSamplingDuration;
            IgnoreRetryAfter(options);
        });
        pipeline.SelectPipelineBy(_ => request => ErpHop.CircuitOf(request.RequestUri!));
    }

    // No https rule: in-cluster traffic is plain (§10.1), as every hop between two of the platform's services is.
    private static void AddNeighbour<TPort, TAdapter>(
        IServiceCollection services,
        string client,
        IConfiguration configuration,
        string baseUrlKey)
        where TPort : class
        where TAdapter : class, TPort
    {
        Uri address = ReadAddress(configuration, baseUrlKey);

        IHttpClientBuilder builder = services.AddHttpClient<TPort, TAdapter>(
            client,
            http =>
            {
                http.BaseAddress = address;
                http.Timeout = NeighbourHop.TotalRequestTimeout;
                http.MaxResponseContentBufferSize = NeighbourHop.MaxAnswerBytes;
            });

        // A followed redirect would carry this host's token wherever it pointed.
        builder.ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });

        // Resilience first, so it is outermost and a retried attempt asks for a token again (§9.7, §11.5).
        builder.AddStandardResilienceHandler(options =>
        {
            options.TotalRequestTimeout.Timeout = NeighbourHop.TotalRequestTimeout;
            options.AttemptTimeout.Timeout = NeighbourHop.AttemptTimeout;
            options.Retry.MaxRetryAttempts = NeighbourHop.MaxRetryAttempts;
            options.Retry.Delay = NeighbourHop.RetryDelay;
            options.Retry.MaxDelay = NeighbourHop.MaxRetryDelay;
            options.CircuitBreaker.MinimumThroughput = NeighbourHop.CircuitBreakerMinimumThroughput;
            options.CircuitBreaker.SamplingDuration = NeighbourHop.CircuitBreakerSamplingDuration;
            IgnoreRetryAfter(options);
        });

        builder.AddHttpMessageHandler<ClientCredentialsHandler>();
    }

    // MaxDelay does not cap a Retry-After, so one long header would spend the page's budget.
    private static void IgnoreRetryAfter(HttpStandardResilienceOptions options) =>
        options.Retry.ShouldRetryAfterHeader = false;

    // No message echoes the configured value, since an address can carry user information.
    private static Uri ReadAddress(IConfiguration configuration, string key)
    {
        if (!Uri.TryCreate(configuration[key], UriKind.Absolute, out Uri? address) ||
            address.Scheme is not ("https" or "http"))
        {
            throw new InvalidOperationException($"{key} is not configured as an absolute HTTP(S) address.");
        }

        // A credential would travel wherever the address is printed, and no request would keep the other two.
        if (address is not { UserInfo: "", Query: "", Fragment: "" })
            throw new InvalidOperationException($"{key} carries user information, a query or a fragment.");

        // A trailing slash, or a relative request would replace the base address's last segment.
        return new Uri(address.AbsoluteUri.TrimEnd('/') + "/");
    }
}
