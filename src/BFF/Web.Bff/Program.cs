using Catalog.Pricing.V1;
using Inventory.Stock.V1;
using Ordering.Purchases.V1;
using Common.Infrastructure.Identity;
using Common.Web;
using FluentValidation;
using Microsoft.Extensions.Http.Resilience;
using Polly;
using Web.Bff;
using Web.Bff.Addresses;
using Web.Bff.Assistant;
using Web.Bff.Devices;
using Web.Bff.Endpoints;
using Web.Bff.Messaging;
using Web.Bff.Orders;
using Web.Bff.Preferences;
using Web.Bff.ProductImages;

if (args is [HealthProbe.Argument]) Environment.Exit(await HealthProbe.RunAsync());   // §14.1's healthcheck

Program.Build(args).Run();

// Top-level statements compile to an internal Program, which WebApplicationFactory<Program> cannot see (§12.4).
public partial class Program
{
    /// <summary>This host, built and not yet run: what the entry point above runs, and what ADR-226's composite host
    /// runs beside the others, each in a container of its own.</summary>
    public static WebApplication Build(string[] args, HostPlacement? placement = null)
    {
        WebApplicationBuilder builder = HostPlacement.CreateBuilder<Program>(args, placement);

        builder.Host.UseDefaultServiceProvider(o =>
        {
            o.ValidateOnBuild = true;
            o.ValidateScopes = true;
        });

        builder.AddCommonWebDefaults();                 // §13.2

        // ADR-223: the assistant's release registers no bus and no store, so its pod mounts neither credential.
        bool assistantOnly = AssistantOptions.ServesAlone(builder.Configuration);

        // §9.7's fallback for this host's outbound calls, so it lives here rather than in Common.Web.
        builder.Services.AddExceptionHandler<UpstreamExceptionHandler>();

        // §6.4's validator; with no handler pipeline in this host, the endpoint calls it itself.
        builder.Services.AddSingleton<IValidator<QuoteRequest>, QuoteRequestValidator>();

        // §9.7, §11.5 — this host's client-credentials registrations (ADR-052); the binding is its own (§15.4).
        builder.Services.AddTransient<ClientCredentialsHandler>();
        builder.Services.AddSingleton<ITokenCache, CachingTokenClient>();

        builder.Services.AddSingleton(TimeProvider.System);

        // ADR-051's projection: its schema, its inbox purge and its readiness check (§7.1, §9.5, §13.5).
        builder.Services.AddBffPersistence(builder.Configuration);

        // Validated at start: IOptions<T> always resolves, so ValidateOnBuild cannot see a forgotten binding (§15.4).
        builder.Services
            .AddOptions<ServiceIdentityOptions>()
            .BindConfiguration(ServiceIdentityOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        builder.Services.AddSingleton(new AuthorityKeyName(AuthenticationExtensions.AuthorityKey));

        // The authority §11.3 validates against; its trailing slash keeps a relative discovery path inside the realm.
        builder.Services.AddTokenClient(builder.Configuration[AuthenticationExtensions.AuthorityKey]!);

        // A local rather than one chain, because AddStandardResilienceHandler returns a different builder (§9.7).
        IHttpClientBuilder pricing = builder.Services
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

        // §10.4's outbound half: the correlation ID crosses the synchronous hop (§9.7).
        builder.Services.AddTransient<CorrelationIdHandler>();
        pricing.AddHttpMessageHandler<CorrelationIdHandler>();

        // ADR-154's availability hop to Inventory, on the pricing hop's terms and in the same order (§9.7, §11.5).
        IHttpClientBuilder stock = builder.Services
            .AddGrpcClient<Stock.StockClient>(StockHop.ClientName, o => o.Address = StockHop.Address);

        stock
            .AddStandardResilienceHandler(options =>
            {
                options.TotalRequestTimeout.Timeout = StockHop.TotalRequestTimeout;

                options.Retry.MaxRetryAttempts = StockHop.MaxRetryAttempts;
                options.Retry.BackoffType = DelayBackoffType.Exponential;
                options.Retry.UseJitter = true;
                options.Retry.Delay = StockHop.RetryDelay;

                options.Retry.MaxDelay = StockHop.MaxRetryDelay;

                options.AttemptTimeout.Timeout = StockHop.AttemptTimeout;

                options.CircuitBreaker.FailureRatio = StockHop.CircuitBreakerFailureRatio;
                options.CircuitBreaker.MinimumThroughput = StockHop.CircuitBreakerMinimumThroughput;
                options.CircuitBreaker.BreakDuration = StockHop.CircuitBreakerBreakDuration;
            });

        stock.AddHttpMessageHandler<ClientCredentialsHandler>();
        stock.AddHttpMessageHandler<CorrelationIdHandler>();

        // ADR-365's hop to Ordering, on the same terms but for the credential: the customer's own, of their turn.
        IHttpClientBuilder regular = builder.Services
            .AddGrpcClient<RegularPurchases.RegularPurchasesClient>(
                RegularPurchasesHop.ClientName,
                o => o.Address = RegularPurchasesHop.Address);

        regular
            .AddStandardResilienceHandler(options =>
            {
                options.TotalRequestTimeout.Timeout = RegularPurchasesHop.TotalRequestTimeout;

                options.Retry.MaxRetryAttempts = RegularPurchasesHop.MaxRetryAttempts;
                options.Retry.BackoffType = DelayBackoffType.Exponential;
                options.Retry.UseJitter = true;
                options.Retry.Delay = RegularPurchasesHop.RetryDelay;

                options.Retry.MaxDelay = RegularPurchasesHop.MaxRetryDelay;

                options.AttemptTimeout.Timeout = RegularPurchasesHop.AttemptTimeout;

                options.CircuitBreaker.FailureRatio = RegularPurchasesHop.CircuitBreakerFailureRatio;
                options.CircuitBreaker.MinimumThroughput = RegularPurchasesHop.CircuitBreakerMinimumThroughput;
                options.CircuitBreaker.BreakDuration = RegularPurchasesHop.CircuitBreakerBreakDuration;
            });

        builder.Services.AddTransient<TurnCredentialHandler>();
        regular.AddHttpMessageHandler<TurnCredentialHandler>();
        regular.AddHttpMessageHandler<CorrelationIdHandler>();

        // ADR-051's projection and the bus that feeds it; the bus's check joins SQL's in readiness (§13.5).
        if (!assistantOnly)
        {
            builder.Services.AddOrderProjection();
            builder.Services.AddMassTransitMessaging(builder.Configuration);
        }

        // E.6.10's read over the projection; a singleton, as the connection factory it holds is (§6.5).
        builder.Services.AddSingleton<OrderReader>();

        // ADR-108's stream over that read; it holds no state of its own between polls, so a singleton is safe.
        builder.Services.AddSingleton<OrderEventStream>();
        builder.Services.AddRateLimiter(o => o.AddPolicy(OrderStreamPolicy.Name, new OrderStreamPolicy()));   // ADR-222

        // E.6.12's saved addresses, in this host's own schema (ADR-107); the endpoint calls the validator (§6.4).
        builder.Services.AddSingleton<SavedAddressStore>();
        builder.Services.AddSingleton<IValidator<SavedAddress>, SavedAddressValidator>();

        // E.6.13's registration: ADR-117's hop to Notifications, under the caller's token rather than this host's.
        builder.Services.AddDeviceRegistration();

        // E.6.14's preferences: ADR-120's journal on the same hop, under the caller's token too.
        builder.Services.AddNotificationPreferences();

        // E.6.11's upload: the store it signs for, and the permission that gates it (§11.4).
        if (!assistantOnly)
            builder.Services.AddProductImageUploads();

        builder.Services
            .AddAuthorizationBuilder()
            .AddPolicy(BffPermissions.CatalogWrite, p => p.RequirePermission(BffPermissions.CatalogWrite));

        // ADR-151's assistant: off unless Assistant:Provider names one, then a per-customer limit on opening and on
        // turns.
        builder.Services.AddCustomerAssistant();

        WebApplication app = HostPlacement.Build(builder, placement);

        // Middleware order is behaviour, not formatting (§4.2); forwarded headers and CORS are the edge's.
        app.UseSecurityHeaders();
        app.UseExceptionHandler();        // §10.5 — catches every fault below it
        app.UseCorrelationId();           // §10.4 — above everything else that logs
        app.UseRequestTimeouts();         // §9.7 — below the exception handler, which would answer 499

        // Above the auth pair, because it converts the bodiless challenge and forbid they write.
        app.UseStatusCodePages();         // §10.5 — 401 and 403 as problem+json
        app.UseAuthentication();          // §11.3 — populates HttpContext.User
        app.UseAuthorization();           // §11.4
        app.UseRateLimiter();             // ADR-151 — below authentication, as its partition is the subject

        // SQL and, where registered, the bus gate readiness (§13.5); no hop's service does, or its outage would
        // unready us.
        app.MapCommonHealthEndpoints();   // §13.5 — anonymous; kubelet carries no token

        // The gateway routes the assistant's release its paths alone (ADR-153), and the upload route's signer is not
        // here.
        if (!assistantOnly)
        {
            app.MapCheckoutEndpoints();
            app.MapOrderEndpoints();          // E.6.10 — ADR-051's projection, no hop
            app.MapSavedAddressEndpoints();   // E.6.12 — ADR-272's address book, no hop
            app.MapProductImageEndpoints();   // E.6.11 — signs a URL locally, no hop
            app.MapDeviceEndpoints();         // E.6.13 — ADR-117's registration, one hop to Notifications
            app.MapPreferenceEndpoints();     // E.6.14 — ADR-120's journal, one hop to Notifications
        }

        app.MapAssistantEndpoints();      // ADR-151 — the AI assistant, off by default

        return app;
    }
}
