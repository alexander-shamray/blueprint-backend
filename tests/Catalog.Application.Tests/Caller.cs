using System.Security.Claims;
using Common.Application;
using Common.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Catalog.Application.Tests;

/// <summary>
/// Dispatches as a signed-in caller, by giving the request's accessor the principal <c>HttpContextCurrentUser</c>
/// reads, since an ownership check (ADR-074) has no subject to compare on a bare dispatch.
/// </summary>
internal static class Caller
{
    public static Task<TResult> SendAsync<TResult>(
        IServiceProvider services,
        ICommand<TResult> command,
        Guid caller,
        string? permission = null) =>
        AsAsync(
            services,
            caller.ToString(),
            permission,
            dispatcher => dispatcher.SendAsync(command, TestContext.Current.CancellationToken));

    /// <summary>The same as a caller whose subject is the text given, which need not be a GUID.</summary>
    public static Task<TResult> SendAsync<TResult>(
        IServiceProvider services,
        ICommand<TResult> command,
        string subject) =>
        AsAsync(
            services,
            subject,
            null,
            dispatcher => dispatcher.SendAsync(command, TestContext.Current.CancellationToken));

    /// <summary>The same for a read narrowed to the caller's own rows.</summary>
    public static Task<TResult> QueryAsync<TResult>(IServiceProvider services, IQuery<TResult> query, Guid caller) =>
        AsAsync(
            services,
            caller.ToString(),
            null,
            dispatcher => dispatcher.QueryAsync(query, TestContext.Current.CancellationToken));

    private static async Task<TResult> AsAsync<TResult>(
        IServiceProvider services,
        string subject,
        string? permission,
        Func<IDispatcher, Task<TResult>> dispatch)
    {
        IHttpContextAccessor accessor = services.GetRequiredService<IHttpContextAccessor>();
        accessor.HttpContext = new DefaultHttpContext
        {
            // PermissionClaim.Type, so an override a handler asks of the claim (§11.4) reads what it reads in a host.
            User = new ClaimsPrincipal(
                new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.NameIdentifier, subject),
                        .. permission is null ? Array.Empty<Claim>() : [new Claim(PermissionClaim.Type, permission)]
                    ],
                    "Test"))
        };

        try
        {
            return await dispatch(services.GetRequiredService<IDispatcher>());
        }
        finally
        {
            // The accessor's holder is shared down the flow, so a principal left behind would follow later dispatches.
            accessor.HttpContext = null;
        }
    }
}
