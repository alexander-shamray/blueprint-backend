using Inventory.Api;
using Inventory.Api.Endpoints;
using Inventory.Api.Grpc;
using Inventory.Application;
using Inventory.Infrastructure;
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
        builder.Services.AddInventoryApplication();       // §6.2
        builder.Services.AddInventoryInfrastructure(builder.Configuration);   // §4.2, §7.1

        // Appendix C's OpenAPI deliverable: document only, no UI.
        builder.Services.AddCommonOpenApi();

        // ADR-154's server half; the interceptor keeps a malformed request from reaching the BFF as Unknown.
        builder.Services.AddGrpc(o => o.Interceptors.Add<ValidationInterceptor>());

        // RequirePermission, so the claim type is PermissionClaim.Type's alone (§11.4).
        builder.Services
            .AddAuthorizationBuilder()
            .AddPolicy(InventoryPermissions.Admin, p => p.RequirePermission(InventoryPermissions.Admin))
            .AddPolicy(InventoryPermissions.Import, p => p.RequirePermission(InventoryPermissions.Import));

        WebApplication app = HostPlacement.Build(builder, placement);

        // Middleware order is behaviour, not formatting (§4.2).
        // §10.6's nosniff, above everything, so every response carries it, the handler's 500 included.
        app.UseSecurityHeaders();
        app.UseExceptionHandler();        // §10.5 — catches every fault below it
        app.UseCorrelationId();           // §10.4 — above everything else that logs
        app.UseCommonRequestTimeouts();   // §9.7 — below the exception handler, which would answer 499

        // §10.5's error shape for the bodiless challenge and forbid the middleware below writes.
        app.UseStatusCodePages();         // §10.5 — 401 and 403 as problem+json
        app.UseAuthentication();          // §11.3 — populates HttpContext.User
        app.UseAuthorization();           // §11.4 — evaluates the permission policies

        app.MapCommonHealthEndpoints();   // §13.5 — anonymous; kubelet carries no token
        app.MapOpenApi();

        app.MapStockEndpoints();          // §11.4 — the group fails closed
        app.MapReservationEndpoints();    // §11.4 — the runbook's admin routes, failing closed
        app.MapLocationEndpoints();       // §11.4 — the group fails closed
        app.MapImportEndpoints();         // §11.4 — a service's permission, not an operator's

        // ADR-154. Reachable only on the Http2 endpoint appsettings.json declares; [Authorize] is on the service class.
        // GetAvailability reads, and writes nothing.
        app.MapGrpcPort().MapGrpcService<StockService>().RetrySafe(RetrySafety.ReadOnly);

        return app;
    }
}
