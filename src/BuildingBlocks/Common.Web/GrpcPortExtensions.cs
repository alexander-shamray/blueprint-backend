using System.Collections.Frozen;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Matching;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Common.Web;

/// <summary>§9.7's split of a host's surface between its gRPC port and its other ports.</summary>
public static class GrpcPortExtensions
{
    /// <summary>Matches no endpoint of <see cref="MapGrpcPort"/> off a gRPC port, and no other endpoint on one.
    /// </summary>
    public static IServiceCollection AddGrpcPort(this IServiceCollection services)
    {
        services.TryAddEnumerable(ServiceDescriptor.Singleton<MatcherPolicy, GrpcPortPolicy>());

        return services;
    }

    /// <summary>The builder a host maps its gRPC services on, and nothing else.</summary>
    /// <remarks>A group, so the endpoint gRPC maps for an unknown service stays on the port too (§9.7).</remarks>
    public static RouteGroupBuilder MapGrpcPort(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGroup(string.Empty).WithMetadata(GrpcPortMetadata.Instance);

    /// <summary>Whether a <c>Kestrel:Endpoints</c> entry is a gRPC one, which is an HTTP/2-only one (§9.7).</summary>
    internal static bool IsGrpc(IConfigurationSection endpoint) =>
        string.Equals(endpoint["Protocols"], "Http2", StringComparison.OrdinalIgnoreCase);

    private sealed class GrpcPortMetadata
    {
        public static readonly GrpcPortMetadata Instance = new();
    }

    private sealed class GrpcPortPolicy(IConfiguration configuration) : MatcherPolicy, IEndpointSelectorPolicy
    {
        private readonly FrozenSet<int> _ports = configuration
            .GetSection("Kestrel:Endpoints")
            .GetChildren()
            .Where(IsGrpc)
            .Select(endpoint => endpoint["Url"])
            .OfType<string>()
            .Select(url => BindingAddress.Parse(url).Port)
            .ToFrozenSet();

        public override int Order => 0;

        public bool AppliesToEndpoints(IReadOnlyList<Endpoint> endpoints) =>
            _ports.Count > 0 || endpoints.Any(IsOnGrpcPort);

        public Task ApplyAsync(HttpContext httpContext, CandidateSet candidates)
        {
            // The socket's port, never the Host header's, which the caller writes; 0 is a server with no socket.
            int port = httpContext.Connection.LocalPort;
            if (port == 0)
                return Task.CompletedTask;

            bool grpc = _ports.Contains(port);
            for (int i = 0; i < candidates.Count; i++)
            {
                if (candidates.IsValidCandidate(i) && IsOnGrpcPort(candidates[i].Endpoint) != grpc)
                    candidates.SetValidity(i, false);
            }

            return Task.CompletedTask;
        }

        private static bool IsOnGrpcPort(Endpoint endpoint) =>
            endpoint.Metadata.GetMetadata<GrpcPortMetadata>() is not null;
    }
}
