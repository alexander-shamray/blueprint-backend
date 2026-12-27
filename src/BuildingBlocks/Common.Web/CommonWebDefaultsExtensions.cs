using Common.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Common.Web;

/// <summary>What every host needs identically, in the one call each <c>Program.cs</c> makes (§13.2).</summary>
public static class CommonWebDefaultsExtensions
{
    public static IHostApplicationBuilder AddCommonWebDefaults(this IHostApplicationBuilder builder) =>
        builder.AddCommonWebDefaults(ServiceOptions.OperationTimeout);

    /// <summary>The same, for a host whose requests meet a deadline other than a service's (§9.7).</summary>
    public static IHostApplicationBuilder AddCommonWebDefaults(
        this IHostApplicationBuilder builder,
        TimeSpan requestTimeout)
    {
        builder.AddObservability();                            // §13.2
        builder.AddJwtAuthentication();                        // §11.3

        // The fallback policy makes authorization deny-by-default (ADR-030).
        builder.Services
            .AddAuthorizationBuilder()
            .AddPolicy("authenticated", p => p.RequireAuthenticatedUser())
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

        // §11.4's port, with the accessor ASP.NET Core does not register by default.
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<ICurrentUser, HttpContextCurrentUser>();

        builder.Services.AddCommonProblemDetails();            // §10.5
        builder.Services.AddCommonRequestTimeouts(requestTimeout);   // §9.7
        builder.Services.AddGrpcPort();                        // §9.7
        builder.Services.AddSingleton<IStartupFilter, RequestMetricTags>();   // §13.6

        // Liveness only; readiness checks need connection strings a service owns (§13.5).
        builder.Services.AddHealthChecks();

        builder.Services.AddHostedService<SwitchFileReporter>();   // §13.5

        // Chosen, not inherited: an escaped exception is a defect, so the host stops and is restarted (§13.5).
        builder.Services.Configure<HostOptions>(o =>
            o.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.StopHost);

        return builder;
    }
}
