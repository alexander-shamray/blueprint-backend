using Payments.Application;
using Payments.Infrastructure;
using Payments.Infrastructure.Provider;
using Common.Web;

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

        // Refuse to start on an unsatisfiable dependency or a captured scope, rather than on the first request.
        builder.Host.UseDefaultServiceProvider(o =>
        {
            o.ValidateOnBuild = true;
            o.ValidateScopes = true;
        });

        builder.Configuration.AddOperatorSwitchFile();  // ADR-113
        builder.AddCommonWebDefaults();                 // §13.2
        builder.Services.AddPaymentsApplication(PaymentsHost.Worker);       // §6.2
        builder.Services.AddPaymentsInfrastructure(builder.Configuration, PaymentsHost.Worker);   // §4.2, §7.1

        // ADR-251: the loop asks the provider, so this host names its channels as the API does.
        builder.Services.AddPaymentChannels(builder.Configuration, builder.Environment, coverageCheck: false);

        // No permission policy, as ADR-250 gives this host no API; the auth middleware stays, per §11.2 and ADR-030.

        WebApplication app = HostPlacement.Build(builder, placement);

        // Middleware order is behaviour, not formatting (§4.2).
        // §10.6's nosniff, above everything, so every response carries it, the handler's 500 included.
        app.UseSecurityHeaders();
        app.UseExceptionHandler();        // §10.5 — catches every fault below it
        app.UseCorrelationId();           // §10.4 — above everything else that logs
        app.UseRequestTimeouts();         // §9.7 — below the exception handler, which would answer 499

        // §10.5's error shape for the bodiless challenge and forbid the middleware below writes.
        app.UseStatusCodePages();         // §10.5 — 401 and 403 as problem+json
        app.UseAuthentication();          // §11.3 — populates HttpContext.User
        app.UseAuthorization();           // §11.4 — evaluates the permission policies

        // §13.5's probes are all this host serves; the kubelet reaches the port with no Service in front (§15.3).
        app.MapCommonHealthEndpoints();   // §13.5 — anonymous; kubelet carries no token

        return app;
    }
}
