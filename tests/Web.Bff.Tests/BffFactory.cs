using Common.Infrastructure.Identity;
using Common.Infrastructure.Messaging;
using Common.TestSupport;
using Common.Web;
using Grpc.Net.ClientFactory;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Web.Bff.Devices;
using Web.Bff.ProductImages;

namespace Web.Bff.Tests;

/// <summary>The real BFF host (§12.4), with the identity provider, Catalog and Notifications stood in for.</summary>
/// <remarks>Fake <c>Identity:Client</c> values, as <c>ValidateOnStart</c> needs them to boot (§15.4).</remarks>
public class BffFactory : WebApplicationFactory<Program>
{
    /// <summary>The authority every host over this <c>Program</c> must name (§11.3).</summary>
    public const string UnreachableAuthority = "https://identity.invalid/realms/test";

    /// <summary>The scope the fixture's credentials ask for (§11.5).</summary>
    public const string Scope = "commerce-api";

    /// <summary>A server that does not resolve, so a route that queries it fails and no other route notices.</summary>
    public const string UnreachableDatabase =
        "Server=tcp:sql.invalid,1433;Database=Bff;Encrypt=False;Connect Timeout=1";

    /// <summary>A broker that does not resolve and carries no credential; the bus's start does not wait.</summary>
    public const string UnreachableBroker = "amqp://bff-rabbit.invalid:5672";

    /// <summary>The store a client would be told to <c>PUT</c> to; <c>.invalid</c> never resolves.</summary>
    public const string StoreEndpoint = "https://store.invalid:9000";

    public const string StoreBucket = "product-images";

    /// <summary>The app the fixture's deployment pushes to on FCM (ADR-117).</summary>
    public const string FcmApp = "com.example.shop";

    /// <summary>The app the fixture's deployment pushes to on APNs.</summary>
    public const string ApnsApp = "com.example.shop.ios";

    public Uri? PricingAddress { get; set; }

    public Uri? StockAddress { get; set; }

    public Uri? NotificationsAddress { get; set; }

    public Uri? OrderingAddress { get; set; }

    /// <summary>Keeps §9.7's deadlines over a stub, for the test that is about one of them.</summary>
    /// <remarks>Otherwise a stub a loaded machine starves is retried or given up on (§9.7).</remarks>
    public bool KeepsDeadlines { get; init; }

    /// <summary>The runtime key (§7.1), which <c>BffServiceFixture</c> points at its container.</summary>
    public string DatabaseConnectionString { get; set; } = UnreachableDatabase;

    /// <summary>The bus's key (§9), which <c>BffServiceFixture</c> points at its container.</summary>
    public string BrokerConnectionString { get; set; } = UnreachableBroker;

    /// <summary>The credential handler's token source, in place of <see cref="CachingTokenClient"/>.</summary>
    public RecordingTokenCache Tokens { get; } = new();

    /// <summary>Configuration over the host's own, so a subclass can take a setting away as well as add one.</summary>
    protected virtual IEnumerable<KeyValuePair<string, string?>> Settings =>
    [
        new(AuthenticationExtensions.AuthorityKey, UnreachableAuthority),
        new($"{ServiceIdentityOptions.SectionName}:ClientId", "web-bff-test"),
        new($"{ServiceIdentityOptions.SectionName}:ClientSecret", "not-a-real-secret"),
        new($"{ServiceIdentityOptions.SectionName}:Scope", Scope),
        new("ConnectionStrings:Bff", DatabaseConnectionString),
        new("ConnectionStrings:RabbitMq", BrokerConnectionString),
        .. StoreSettings,
        new($"{PushOptions.SectionName}:Apps:0:AppId", FcmApp),
        new($"{PushOptions.SectionName}:Apps:0:Platform", "fcm"),
        new($"{PushOptions.SectionName}:Apps:1:AppId", ApnsApp),
        new($"{PushOptions.SectionName}:Apps:1:Platform", "apns")
    ];

    /// <summary>ADR-106's store, which the host validates at start (§15.4).</summary>
    protected static IEnumerable<KeyValuePair<string, string?>> StoreSettings =>
    [
        new($"{ObjectStoreOptions.SectionName}:Endpoint", StoreEndpoint),
        new($"{ObjectStoreOptions.SectionName}:Bucket", StoreBucket),
        new($"{ObjectStoreOptions.SectionName}:Region", "us-east-1"),
        new($"{ObjectStoreOptions.SectionName}:AccessKey", "not-a-real-key"),
        new($"{ObjectStoreOptions.SectionName}:SecretKey", "not-a-real-secret"),
        new($"{ObjectStoreOptions.SectionName}:PathStyle", "true")
    ];

    /// <summary>Held, so a host that refuses to start says why.</summary>
    protected override IHost CreateHost(IHostBuilder builder) => HeldStart.Create(builder);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        foreach ((string key, string? value) in Settings)
            builder.UseSetting(key, value);

        builder.ConfigureServices(services =>
        {
            ConfigureAuthentication(services);

            services.RemoveAll<ITokenCache>();
            services.AddSingleton<ITokenCache>(Tokens);

            // §9.5's purge, matched by the ImplementationType AddHostedService<T> sets, so a test drives each pass.
            ServiceDescriptor purge = services.Single(d =>
                d.ServiceType == typeof(IHostedService) &&
                d.ImplementationType == typeof(RetentionPurgeService));
            services.Remove(purge);

            services.AddSingleton<RetentionPurgeService>();

            // After the host's AddGrpcClient, so this wins; the address is not configuration (§15.4).
            if (PricingAddress is not null)
            {
                services.Configure<GrpcClientFactoryOptions>(
                    PricingHop.ClientName,
                    o => o.Address = PricingAddress);
            }

            if (StockAddress is not null)
            {
                services.Configure<GrpcClientFactoryOptions>(
                    StockHop.ClientName,
                    o => o.Address = StockAddress);
            }

            if (OrderingAddress is not null)
            {
                services.Configure<GrpcClientFactoryOptions>(
                    RegularPurchasesHop.ClientName,
                    o => o.Address = OrderingAddress);
            }

            if (NotificationsAddress is not null)
            {
                services.Configure<GrpcClientFactoryOptions>(
                    NotificationsHop.ClientName,
                    o => o.Address = NotificationsAddress);
                services.Configure<GrpcClientFactoryOptions>(
                    NotificationsHop.PreferencesClientName,
                    o => o.Address = NotificationsAddress);
            }

            if (!KeepsDeadlines &&
                (PricingAddress ?? StockAddress ?? NotificationsAddress ?? OrderingAddress) is not null)
            {
                LiftDeadlines(services);
            }
        });
    }

    /// <summary>Lifts every hop's attempt and total, and the host's own request deadline.</summary>
    /// <remarks>The generators, as <c>Timeout</c> is range-checked and stays readable (§9.7).</remarks>
    protected static void LiftDeadlines(IServiceCollection services)
    {
        services.PostConfigureAll<HttpStandardResilienceOptions>(options =>
        {
            options.AttemptTimeout.TimeoutGenerator = _ => ValueTask.FromResult(Timeout.InfiniteTimeSpan);
            options.TotalRequestTimeout.TimeoutGenerator = _ => ValueTask.FromResult(Timeout.InfiniteTimeSpan);
        });
        services.PostConfigure<RequestTimeoutOptions>(options => options.DefaultPolicy = null);
    }

    /// <summary>Swaps the JWT scheme for <see cref="TestAuthHandler"/> (§12.4), fetching no OIDC metadata.</summary>
    private static void ConfigureAuthentication(IServiceCollection services)
    {
        services.Configure<AuthenticationOptions>(o =>
        {
            o.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
            o.DefaultChallengeScheme = TestAuthHandler.SchemeName;
        });

        services
            .AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
    }
}
