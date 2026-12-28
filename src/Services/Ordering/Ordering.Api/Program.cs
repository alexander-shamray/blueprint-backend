using Ordering.Api;
using Ordering.Api.Endpoints;
using Ordering.Api.Grpc;
using Ordering.Application;
using Ordering.Infrastructure;
using Ordering.Infrastructure.Pricing;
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

        // Before the defaults, whose reporter logs a reload of it that failed.
        builder.Configuration.AddPriceHoldFile();
        builder.AddCommonWebDefaults();                 // §13.2
        builder.Services.AddOrderingApplication();       // §6.2
        builder.Services.AddOrderingInfrastructure(builder.Configuration);   // §4.2, §7.1
        builder.Services.AddPricingStep(builder.Configuration, builder.Environment);   // ADR-055, ADR-347
        builder.Services.AddExceptionHandler<CustomerLockNotTakenExceptionHandler>();   // §10.5's 503 for a held lock

        // Appendix C's OpenAPI deliverable: document only, no UI.
        builder.Services.AddCommonOpenApi();

        // ADR-052's and ADR-365's server halves; no interceptor, as the only caller-supplied value is parsed before
        // the dispatcher.
        builder.Services.AddGrpc();

        // RequirePermission, so the claim type is PermissionClaim.Type's alone (§11.4). No orders:admin policy and
        // no orders:personal-data one: each is a claim its handler reads.
        builder.Services
            .AddAuthorizationBuilder()
            .AddPolicy(OrderingPermissions.Write, p => p.RequirePermission(OrderingPermissions.Write))
            .AddPolicy(OrderingPermissions.Cancel, p => p.RequirePermission(OrderingPermissions.Cancel))
            .AddPolicy(
                OrderingPermissions.DeliveryAddress,
                p => p.RequirePermission(OrderingPermissions.DeliveryAddress))
            .AddPolicy(OrderingPermissions.SagaRead, p => p.RequirePermission(OrderingPermissions.SagaRead))
            .AddPolicy(OrderingPermissions.List, p => p.RequirePermission(OrderingPermissions.List))
            .AddPolicy(OrderingPermissions.Fulfil, p => p.RequirePermission(OrderingPermissions.Fulfil));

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

        app.MapOrderEndpoints();          // §11.4 — the group fails closed
        app.MapRegularPurchaseEndpoints();   // ADR-353
        app.MapCartEndpoints();           // ADR-349
        app.MapVisitorCartEndpoints();    // ADR-350, anonymous: the caller's proof is the cart's token
        app.MapSharedCartEndpoints();     // ADR-355, the link's read anonymous
        app.MapPackingEndpoints();        // ADR-330, behind orders:fulfil

        RouteGroupBuilder grpc = app.MapGrpcPort();   // §9.7

        // ADR-052, on the Http2 endpoint appsettings.json declares; [Authorize] travels on the service class, and
        // Get reads one address.
        grpc.MapGrpcService<DeliveryAddressService>().RetrySafe(RetrySafety.ReadOnly);

        // ADR-365, on the same endpoint: the caller's own profile, for the BFF's assistant.
        grpc.MapGrpcService<RegularPurchaseService>().RetrySafe(RetrySafety.ReadOnly);

        return app;
    }
}
