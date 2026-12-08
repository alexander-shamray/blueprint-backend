using Common.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Common.Web;

/// <summary>The read of one process instance's state, mapped the same way in every service (ADR-277).</summary>
public static class ProcessStateExtensions
{
    /// <summary>Maps a read answering <typeparamref name="TState"/>, or 404 where no instance is kept.</summary>
    /// <remarks>The pattern names <c>{id:guid}</c>. The caller adds the permission (§11.4), since an instance need
    /// not know whose it is.</remarks>
    public static RouteHandlerBuilder MapProcessState<TState>(
        this IEndpointRouteBuilder endpoints,
        string pattern,
        Func<Guid, IQuery<TState?>> query)
        where TState : ProcessState =>
        endpoints
            .MapGet(
                pattern,
                async (Guid id, IDispatcher dispatcher, CancellationToken ct) =>
                {
                    TState? state = await dispatcher.QueryAsync(query(id), ct);

                    return state is null ? Results.NotFound() : Results.Ok(state);
                })
            .Produces<TState>()
            .ProducesProblem(StatusCodes.Status404NotFound);
}
