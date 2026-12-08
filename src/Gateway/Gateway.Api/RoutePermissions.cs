using Common.Web;
using Microsoft.AspNetCore.Authorization;

namespace Gateway.Api;

/// <summary>The permissions a deployment's routes name, beside <see cref="GatewayPermissions"/> (ADR-269).</summary>
public static class RoutePermissions
{
    /// <summary>The configuration section, a list, named once (§15.4).</summary>
    public const string SectionName = "RoutePermissions";

    // YARP answers both itself, so a policy registered under either would never run (§10.2).
    private static readonly string[] YarpReserved = ["anonymous", "default"];

    /// <summary>Registers one policy for each entry, named by the permission it requires.</summary>
    /// <remarks>Called after every other registration, so an entry cannot replace a policy (ADR-269).</remarks>
    public static AuthorizationBuilder AddRoutePermissions(
        this AuthorizationBuilder builder,
        IConfiguration configuration)
    {
        string?[] permissions = configuration.GetSection(SectionName).Get<string?[]>() ?? [];

        builder.Services.Configure<AuthorizationOptions>(options =>
        {
            for (int i = 0; i < permissions.Length; i++)
                Register(options, i, permissions[i]);
        });

        return builder;
    }

    private static void Register(AuthorizationOptions options, int index, string? permission)
    {
        if (string.IsNullOrWhiteSpace(permission))
            throw new InvalidOperationException($"'{SectionName}:{index}' is blank. Name a permission (ADR-269).");

        // GetPolicy compares without case, and AddPolicy would replace what it finds without a word.
        if (YarpReserved.Contains(permission, StringComparer.OrdinalIgnoreCase) ||
            options.GetPolicy(permission) is not null)
        {
            throw new InvalidOperationException(
                $"'{SectionName}:{index}' names '{permission}', which YARP reserves or another policy already holds. " +
                "An entry registers a policy of its own, so name a permission that has none (ADR-269).");
        }

        options.AddPolicy(permission, p => p.RequirePermission(permission));
    }
}
