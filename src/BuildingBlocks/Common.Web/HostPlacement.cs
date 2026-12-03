using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Common.Web;

/// <summary>Where a host is built when something other than its own entry point builds it (ADR-226).</summary>
/// <remarks>A host's <c>Build</c> takes one and its entry point passes none, so ADR-226's default form reads
/// its configuration and registers its services as it does without one.</remarks>
public sealed class HostPlacement
{
    /// <summary>The directory the host reads its own <c>appsettings.json</c> from; null leaves the default.</summary>
    public string? ContentRoot { get; init; }

    /// <summary>Sources laid over the host's own, before <c>Build</c> reads its first key.</summary>
    public Action<IConfigurationManager>? Configuration { get; init; }

    /// <summary>Registrations made after every one of the host's own, so one of them can replace a host's.</summary>
    public Action<IServiceCollection>? Services { get; init; }

    /// <summary>The builder a host's <c>Build</c> starts from, named for the host's own assembly.</summary>
    /// <remarks>The name is the entry assembly's by default, which is the host's only while the host is the process;
    /// <see cref="ObservabilityExtensions.AddObservability"/> and the Redis key prefix both read it.</remarks>
    public static WebApplicationBuilder CreateBuilder<TProgram>(string[] args, HostPlacement? placement)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ApplicationName = typeof(TProgram).Assembly.GetName().Name,
            ContentRootPath = placement?.ContentRoot
        });

        placement?.Configuration?.Invoke(builder.Configuration);

        return builder;
    }

    /// <summary>Builds the host once <see cref="Services"/> has had the last word on its registrations.</summary>
    public static WebApplication Build(WebApplicationBuilder builder, HostPlacement? placement)
    {
        ArgumentNullException.ThrowIfNull(builder);

        placement?.Services?.Invoke(builder.Services);

        return builder.Build();
    }
}
