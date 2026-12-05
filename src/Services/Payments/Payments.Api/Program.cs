using Payments.Api;
using Payments.Api.Endpoints;
using Payments.Application;
using Payments.Infrastructure;
using Payments.Infrastructure.Provider;
using Common.Web;

if (args is [HealthProbe.Argument]) Environment.Exit(await HealthProbe.RunAsync());   // §14.1's healthcheck

Program.Build(args).Run();

// Top-level statements compile to an internal Program, which WebApplicationFactory cannot see (§12.4).
public partial class Program
{
    /// <summary>This host, built and not yet run: what the entry point above runs, and what ADR-226's composite host
    /// runs beside the others, each in a container of its own.</summary>
    public static WebApplication Build(string[] args, HostPlacement? placement = null)
    {
        WebApplicationBuilder builder = HostPlacement.CreateBuilder<Program>(args, placement);

        // Refuse to start on an unsatisfiable dependency or a captured scope, rather than on the first request.
        builder.Host.UseDefaultServiceProvider(o =>
        {
            o.ValidateOnBuild = true;
            o.ValidateScopes = true;
        });

        builder.AddCommonWebDefaults();                 // §13.2
        builder.Services.AddPaymentsApplication(PaymentsHost.Api);       // §6.2
        builder.Services.AddPaymentsInfrastructure(builder.Configuration, PaymentsHost.Api);   // §4.2, §7.1

        // §3.1's anti-corruption layer; its address is read, and its scheme checked, eagerly.
        builder.Services.AddPaymentChannels(builder.Configuration, builder.Environment);

        // Appendix C's OpenAPI deliverable: document only, no UI.
        builder.Services.AddCommonOpenApi();

        // RequirePermission, so the claim type is PermissionClaim.Type's alone (§11.4).
        builder.Services
            .AddAuthorizationBuilder()
            .AddPolicy(PaymentsPermissions.Admin, p => p.RequirePermission(PaymentsPermissions.Admin));

        // ADR-245's two windows for the notification ingress, validated at start as every host's options are (§15.4).
        builder.Services
            .AddOptions<NotificationIngressOptions>()
            .BindConfiguration(NotificationIngressOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        builder.Services.AddSingleton<NotificationMetrics>();
        builder.Services.AddSingleton<NotificationBudget>();
        builder.Services.AddRateLimiter(o =>
            o.AddPolicy<string, NotificationRatePolicy>(NotificationRatePolicy.Name));

        WebApplication app = HostPlacement.Build(builder, placement);

        // Middleware order is behaviour, not formatting (§4.2).
        // §10.6's nosniff, above everything, so every response carries it, the handler's 500 included.
        app.UseSecurityHeaders();
        app.UseExceptionHandler();        // §10.5 — catches every fault below it
        app.UseCorrelationId();           // §10.4 — above everything else that logs
        app.UseRequestTimeouts();         // §9.7 — below the exception handler, which would answer 499

        // §10.5's error shape for the bodiless challenge and forbid the middleware below writes.
        app.UseStatusCodePages();         // §10.5 — 401 and 403 as problem+json

        // ADR-245: above authentication, so a request over its address's window costs no token validation either.
        app.UseRateLimiter();
        app.UseAuthentication();          // §11.3 — populates HttpContext.User
        app.UseAuthorization();           // §11.4 — evaluates the permission policies

        app.MapCommonHealthEndpoints();   // §13.5 — anonymous; kubelet carries no token
        app.MapOpenApi();

        app.MapPaymentEndpoints();        // §11.4 — the group fails closed
        app.MapNotificationEndpoints();   // ADR-241 — anonymous, authenticated by the channel's signature

        return app;
    }
}
