using System.Diagnostics;
using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Common.Web;
using Gateway.Api;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Context.Propagation;

if (args is [HealthProbe.Argument]) Environment.Exit(await HealthProbe.RunAsync());   // §14.1's healthcheck

Program.Build(args).Run();

// Top-level statements compile to an internal Program, which
// WebApplicationFactory<Program> cannot see from another assembly (§12.4).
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

        builder.Configuration.AddRouteSwitchFile();                   // ADR-119
        builder.AddCommonWebDefaults(GatewayLimits.RequestTimeout);   // §13.2, §9.7

        // ADR-083's root trace per request, which needs both: the hosting layer's propagator and OpenTelemetry's.
        builder.Services.AddSingleton<DistributedContextPropagator, EdgeTracePropagator>();
        Sdk.SetDefaultTextMapPropagator(new TraceContextPropagator());

        // §10.1's request size limit; GatewayLimits argues the number.
        builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = GatewayLimits.MaxRequestBodyBytes);

        // §10.1's response compression; EnableForHttps is true against BREACH (ADR-020).
        builder.Services.AddResponseCompression(o => o.EnableForHttps = true);

        // ADR-020's no-transform. Replace, because AddResponseCompression's TryAddSingleton would let order decide.
        builder.Services.Replace(
            ServiceDescriptor.Singleton<IResponseCompressionProvider, NoTransformResponseCompressionProvider>());

        // §10.2.
        builder.Services
            .AddReverseProxy()
            .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"))
            .AddConfigFilter<SuspendableRouteFilter>();   // ADR-116: only a cluster ADR-104 lets an operator stop

        // §10.3's budgets; an unset section keeps the platform's, and a budget the limiter would refuse stops the host.
        builder.Services
            .AddOptions<GatewayRateLimitOptions>()
            .BindConfiguration(GatewayRateLimitOptions.SectionName)
            .ValidateOnStart();
        builder.Services.AddSingleton<IValidateOptions<GatewayRateLimitOptions>, GatewayRateLimitOptionsValidator>();

        // §10.3; this registration does nothing without UseRateLimiter below.
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            options.AddPolicy(
                GatewayRateLimiterPolicies.Anonymous,
                context => RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: RateLimitPartitionKey.ForAddress(context.Connection.RemoteIpAddress),
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = Budgets(context).AnonymousPermitLimit,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = Budgets(context).AnonymousQueueLimit
                    }));

            // The same window on its own count, since a cart opened is a row kept for days (ADR-350).
            options.AddPolicy(
                GatewayRateLimiterPolicies.VisitorCart,
                context => RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: RateLimitPartitionKey.ForAddress(context.Connection.RemoteIpAddress),
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = Budgets(context).VisitorCartPermitLimit,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0
                    }));

            // On its own count too, since each change may try a discount code (ADR-429).
            options.AddPolicy(
                GatewayRateLimiterPolicies.VisitorCartTerms,
                context => RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: RateLimitPartitionKey.ForAddress(context.Connection.RemoteIpAddress),
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = Budgets(context).VisitorCartTermsPermitLimit,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0
                    }));

            // The address fallback is for an anonymous caller on an authenticated route, not cover for pipeline order.
            options.AddPolicy(
                GatewayRateLimiterPolicies.Authenticated,
                context => RateLimitPartition.GetTokenBucketLimiter(
                    partitionKey: context.User.FindFirstValue(ClaimTypes.NameIdentifier) ??
                        RateLimitPartitionKey.ForAddress(context.Connection.RemoteIpAddress),
                    factory: _ => new TokenBucketRateLimiterOptions
                    {
                        TokenLimit = Budgets(context).AuthenticatedTokenLimit,
                        TokensPerPeriod = Budgets(context).AuthenticatedTokensPerPeriod,
                        ReplenishmentPeriod = TimeSpan.FromMinutes(1),
                        QueueLimit = Budgets(context).AuthenticatedQueueLimit,
                        AutoReplenishment = true
                    }));

            // Through IProblemDetailsService, so a 429 has the one error shape of §10.5.
            options.OnRejected = async (context, _) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter =
                        RetryAfterHeader.Seconds(retryAfter).ToString(CultureInfo.InvariantCulture);
                }

                context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;

                IProblemDetailsService problems = context.HttpContext.RequestServices
                    .GetRequiredService<IProblemDetailsService>();

                // Try, so a caller that accepts no problem body still gets the 429 and its header (§10.3).
                await problems.TryWriteAsync(new ProblemDetailsContext
                {
                    HttpContext = context.HttpContext,
                    ProblemDetails =
                    {
                        Status = StatusCodes.Status429TooManyRequests,
                        Title = "Too many requests",
                        Type = "https://tools.ietf.org/html/rfc6585#section-4"
                    }
                });
            };
        });

        // §10.2's route policies beyond Common.Web's "authenticated", as permission checks for §11.4's reason.
        builder.Services
            .AddAuthorizationBuilder()
            .AddPolicy(GatewayPermissions.ExchangeAdmin, p => p.RequirePermission(GatewayPermissions.ExchangeAdmin))
            .AddPolicy(GatewayPermissions.InventoryAdmin, p => p.RequirePermission(GatewayPermissions.InventoryAdmin))
            .AddPolicy(GatewayPermissions.OrdersFulfil, p => p.RequirePermission(GatewayPermissions.OrdersFulfil))
            .AddPolicy(GatewayPermissions.PaymentsAdmin, p => p.RequirePermission(GatewayPermissions.PaymentsAdmin))
            .AddPolicy(GatewayPermissions.PrivacyErase, p => p.RequirePermission(GatewayPermissions.PrivacyErase))
            .AddRoutePermissions(builder.Configuration);   // ADR-269: a deployment's own, and last

        // Each is optional, and required once switched on: "on but unconfigured" is a silent defect.
        bool behindProxy = builder.Configuration.GetValue<bool>("Ingress:Enabled");
        bool corsEnabled = builder.Configuration.GetValue<bool>("Cors:Enabled");

        if (behindProxy)
        {
            // Read and parsed here, not in the Configure callback, so a missing or malformed section fails at startup.
            System.Net.IPNetwork[] trusted =
            [
                .. builder.Configuration.GetRequiredSection("Ingress:TrustedNetworks").Get<string[]>()!
                    .Select(System.Net.IPNetwork.Parse)
            ];

            // A trusted network lets every address in it choose its own X-Forwarded-For, so ADR-214 holds it to
            // ADR-080's floor: 0.0.0.0/0 is not an ingress, and every client behind it would pick its own rate-limit
            // partition.
            static bool WiderThanASlash8(System.Net.IPNetwork network)
            {
                if (network.PrefixLength < 8)
                    return true;

                if (network.BaseAddress.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6 ||
                    network.PrefixLength >= 104)
                    return false;

                // The dual-mode listener sees an IPv4 client as ::ffff:a.b.c.d, so a network reaching ::ffff:0:0/96 is
                // held to a /104, a /8 of IPv4 inside it. Compared on the prefix bits, since IPNetwork.Contains answers
                // true for fd00::/8 and ::ffff:0.0.0.0 on .NET 10, measured.
                UInt128 address = System.Buffers.Binary.BinaryPrimitives.ReadUInt128BigEndian(
                    network.BaseAddress.GetAddressBytes());
                UInt128 mapped = (UInt128)0xFFFF << 32;
                UInt128 mask = UInt128.MaxValue << (128 - Math.Min(network.PrefixLength, 96));

                return (address & mask) == (mapped & mask);
            }

            if (trusted.Any(WiderThanASlash8))
            {
                throw new InvalidOperationException(
                    "'Ingress:TrustedNetworks' holds a network wider than a /8. Every address in a trusted network " +
                    "chooses its own forwarded client address and scheme, so name the ingress controller's own range " +
                    "(ADR-214, §15.3).");
            }

            builder.Services.Configure<ForwardedHeadersOptions>(o =>
            {
                o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;

                // Trust only the ingress: opened to all, any client could choose its own rate-limit partition.
                // KnownNetworks carries ASPDEPR005, an error under ADR-019; IPNetwork is qualified past HttpOverrides'
                // own.
                o.KnownIPNetworks.Clear();
                o.KnownProxies.Clear();

                foreach (System.Net.IPNetwork network in trusted)
                    o.KnownIPNetworks.Add(network);
            });
        }

        // Only when browsers call the gateway directly (§14.1); read here for the reason above.
        if (corsEnabled)
        {
            string[] origins = builder.Configuration.GetRequiredSection("Cors:Origins").Get<string[]>() ?? [];

            if (origins.Length == 0 || origins.Any(string.IsNullOrWhiteSpace))
            {
                throw new InvalidOperationException(
                    "'Cors:Origins' is enabled but holds no usable origin. An empty or blank entry yields a policy " +
                    "matching nothing, so every browser request fails while the host reports healthy (§15.4).");
            }

            if (origins.Any(o => o == "*"))
            {
                throw new InvalidOperationException(
                    "'Cors:Origins' contains '*', which cannot be combined with AllowCredentials — ASP.NET Core " +
                    "throws when the policy is built, on the first preflight rather than at startup. Name the " +
                    "origins, or drop credentials as a deliberate separate decision (ADR-384).");
            }

            // One equality with the canonical origin rather than a list of prohibitions: the ways a string can be
            // an origin are finite and the ways it can fail are not. UserInfo is tested apart; the authority keeps it.
            // A custom scheme is a packaged app's own page, whose one form is that scheme at localhost (ADR-384).
            int[] malformed =
            [
                .. origins
                    .Select((origin, index) => (origin, index))
                    .Where(entry =>
                        !Uri.TryCreate(entry.origin, UriKind.Absolute, out Uri? parsed) ||
                        parsed.UserInfo.Length > 0 ||
                        !string.Equals(
                            entry.origin,
                            parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps
                                ? parsed.GetLeftPart(UriPartial.Authority)
                                : $"{parsed.Scheme}://localhost",
                            StringComparison.Ordinal))
                    .Select(entry => entry.index)
            ];

            // Indexes, never the values: a message reaches the logs, where §13.4's redactor cannot see a secret.
            if (malformed.Length > 0)
            {
                throw new InvalidOperationException(
                    $"'Cors:Origins' is not a canonical origin at index {string.Join(", ", malformed)}. One is an " +
                    "http or https scheme, a host and a port only when it is not the scheme's default, or a packaged " +
                    "app's own scheme at localhost with no port, in lowercase: the check is one equality with that " +
                    "canonical form (§4.2, ADR-384). The value is deliberately not echoed (§13.4).");
            }

            // Optional, unlike the origins: absent, only the gateway's own two are exposed (ADR-393).
            IConfigurationSection exposedSection = builder.Configuration.GetSection("Cors:ExposedHeaders");
            string[] exposed = exposedSection.Get<string[]>() ?? [];

            if (!string.IsNullOrEmpty(exposedSection.Value))
            {
                throw new InvalidOperationException(
                    "'Cors:ExposedHeaders' is one value and not a list, which binds to no entry and would expose " +
                    "nothing in silence. Give each name an index of its own, from Cors__ExposedHeaders__0 (ADR-393).");
            }

            // RFC 9110's token characters.
            static bool IsHeaderName(string name) =>
                !string.IsNullOrEmpty(name) &&
                name.All(c => char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c, StringComparison.Ordinal));

            int[] unusable =
            [
                .. exposed
                    .Select((name, index) => (name, index))
                    .Where(entry => entry.name == "*" || !IsHeaderName(entry.name))
                    .Select(entry => entry.index)
            ];

            if (unusable.Length > 0)
            {
                throw new InvalidOperationException(
                    $"'Cors:ExposedHeaders' holds no usable header name at index {string.Join(", ", unusable)}. Each " +
                    "entry is one header's name with no space, comma or colon, and never '*', which a browser reads " +
                    "as a header of that name beside AllowCredentials (ADR-393). The value is deliberately not " +
                    "echoed (§13.4).");
            }

            builder.Services
                .AddCors(o =>
                    o.AddDefaultPolicy(p => p
                        .WithOrigins(origins)
                        .AllowAnyHeader()
                        .AllowAnyMethod()
                        // Neither header is CORS-safelisted, so a browser cannot read either without this.
                        .WithExposedHeaders(["Retry-After", CorrelationIdExtensions.Header, .. exposed])
                        .AllowCredentials()));
        }

        WebApplication app = HostPlacement.Build(builder, placement);

        // Middleware order is behaviour, not formatting (§4.2).
        // §10.6's header on every response, the exception handler's 500 included.
        app.UseSecurityHeaders();
        app.UseExceptionHandler();        // §10.5 — catches every fault below it
        app.UseCorrelationId();           // §10.4 — adopts a plausible client ID, replaces any other
        app.UseCommonRequestTimeouts();   // §9.7 — below the exception handler, which would answer 499

        // Above every writer it has to compress, because it works by replacing the response body feature.
        app.UseResponseCompression();     // §10.1, ADR-020

        // Above the auth pair, because it converts the bodiless challenge and forbid they write.
        app.UseStatusCodePages();         // §10.5

        // Above everything that reads the client address; skipped at the edge (Compose), where a forwarded header
        // would let a caller choose its own rate-limit bucket.
        if (behindProxy)
            app.UseForwardedHeaders();

        if (corsEnabled)
            app.UseCors();

        // Authentication before the limiter, because §10.3's "authenticated" policy partitions on the subject claim.
        app.UseAuthentication();          // §11.3
        app.UseRateLimiter();             // §10.3 — needs the user, precedes policy work
        app.UseAuthorization();           // §11.4

        // MapReverseProxy()'s own three steps, beneath the one that keeps the edge's deadline a 504 (§9.7) and the one
        // that answers a switched-off route's 503 first, so nothing is forwarded (§10.5).
        app.MapReverseProxy(proxy =>
        {
            proxy.Use(SuspendedRoute.AnswerAsync);
            proxy.Use(ProxyDeadline.RethrowAsync);
            proxy.UseSessionAffinity();
            proxy.UseLoadBalancing();
            proxy.UsePassiveHealthChecks();
        });

        // The edge owns no database and no broker, so its readiness set is empty (§10.1).
        // §13.5 — anonymous; kubelet carries no token.
        app.MapCommonHealthEndpoints(ownsNoReadinessDependencies: true);

        return app;
    }

    // Read per partition, not captured at registration, so the budgets are the bound and validated ones.
    private static GatewayRateLimitOptions Budgets(HttpContext context) =>
        context.RequestServices.GetRequiredService<IOptions<GatewayRateLimitOptions>>().Value;
}
