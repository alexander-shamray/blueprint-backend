using Common.Infrastructure.Identity;
using Common.Web;
using Exchange.Api;
using Exchange.Api.Endpoints;
using Exchange.Application;
using Exchange.Infrastructure;
using Exchange.Infrastructure.Erp;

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

        // A missing dependency or a singleton capturing a scoped service stops startup rather than a first request.
        builder.Host.UseDefaultServiceProvider(o =>
        {
            o.ValidateOnBuild = true;
            o.ValidateScopes = true;
        });

        builder.AddCommonWebDefaults();                 // §13.2
        builder.Services.AddExchangeApplication();       // §6.2
        builder.Services.AddExchangeInfrastructure(builder.Configuration);   // §4.2, §7.1

        // ADR-368's exchange, whose two calls to a neighbour this host makes under a grant of its own (§11.5). A
        // deployment that names no ERP makes neither, so it needs no client.
        if (builder.Services.AddErpExchange(builder.Configuration, builder.Environment))
            AddServiceIdentity(builder);

        // Appendix C's OpenAPI deliverable: document only, no UI.
        builder.Services.AddCommonOpenApi();

        // RequirePermission, so the claim type is PermissionClaim.Type's alone (§11.4).
        builder.Services
            .AddAuthorizationBuilder()
            .AddPolicy(ExchangePermissions.Admin, p => p.RequirePermission(ExchangePermissions.Admin));

        WebApplication app = HostPlacement.Build(builder, placement);

        // Middleware order is behaviour, not formatting (§4.2).
        // §10.6's nosniff, above everything and written from OnStarting, so the exception handler's 500 carries it.
        app.UseSecurityHeaders();
        app.UseExceptionHandler();        // §10.5 — catches every fault below it
        app.UseCorrelationId();           // §10.4 — above everything else that logs
        app.UseCommonRequestTimeouts();   // §9.7 — below the exception handler, which would answer 499

        // §10.5's one error shape, for the challenge and forbid the middleware below writes with no body.
        app.UseStatusCodePages();         // §10.5 — 401 and 403 as problem+json
        app.UseAuthentication();          // §11.3 — populates HttpContext.User
        app.UseAuthorization();           // §11.4 — evaluates the permission policies

        app.MapCommonHealthEndpoints();   // §13.5 — anonymous; kubelet carries no token
        app.MapOpenApi();

        app.MapExchangeEndpoints();       // §11.4 — the group fails closed

        return app;
    }

    private static void AddServiceIdentity(WebApplicationBuilder builder)
    {
        builder.Services.AddTransient<ClientCredentialsHandler>();
        builder.Services.AddSingleton<ITokenCache, CachingTokenClient>();

        // Validated at start: IOptions<T> always resolves, so ValidateOnBuild cannot see a forgotten binding (§15.4).
        builder.Services
            .AddOptions<ServiceIdentityOptions>()
            .BindConfiguration(ServiceIdentityOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        builder.Services.AddTokenClient(builder.Configuration[AuthenticationExtensions.AuthorityKey]!);

        // The key's name, so a refused discovery document says which key to fix (§11.3, §11.5).
        builder.Services.AddSingleton(new AuthorityKeyName(AuthenticationExtensions.AuthorityKey));
    }
}
