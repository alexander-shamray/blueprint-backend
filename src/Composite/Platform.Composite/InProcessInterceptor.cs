using System.Security.Claims;
using Common.Web;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.Extensions.Options;

namespace Platform.Composite;

/// <summary>ADR-227's one interceptor, on one client of one host: a call a host here maps never reaches the
/// channel behind it.</summary>
internal sealed class InProcessInterceptor(InProcessGrpc grpc, string host, string client, IServiceProvider caller)
    : Interceptor
{
    private readonly IHttpContextAccessor? _request = caller.GetService<IHttpContextAccessor>();

    private readonly IOptionsMonitor<CallerCarriage> _carriage =
        caller.GetRequiredService<IOptionsMonitor<CallerCarriage>>();

    public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
        TRequest request,
        ClientInterceptorContext<TRequest, TResponse> context,
        AsyncUnaryCallContinuation<TRequest, TResponse> continuation)
    {
        ArgumentNullException.ThrowIfNull(continuation);

        if (grpc.Route(host, context.Method) is not { } method)
            return continuation(request, context);

        InProcessCall call = Start(method, request, context);

        return new AsyncUnaryCall<TResponse>(
            ReplyAsync(call, context.Method),
            call.Headers,
            () => call.Status,
            () => call.Trailers,
            call.Dispose);
    }

    public override TResponse BlockingUnaryCall<TRequest, TResponse>(
        TRequest request,
        ClientInterceptorContext<TRequest, TResponse> context,
        BlockingUnaryCallContinuation<TRequest, TResponse> continuation)
    {
        ArgumentNullException.ThrowIfNull(continuation);

        if (grpc.Route(host, context.Method) is not { } method)
            return continuation(request, context);

        // Blocked on, as Grpc.Net.Client's own blocking call is.
        return ReplyAsync(Start(method, request, context), context.Method).GetAwaiter().GetResult();
    }

    public override AsyncServerStreamingCall<TResponse> AsyncServerStreamingCall<TRequest, TResponse>(
        TRequest request,
        ClientInterceptorContext<TRequest, TResponse> context,
        AsyncServerStreamingCallContinuation<TRequest, TResponse> continuation)
    {
        ArgumentNullException.ThrowIfNull(continuation);
        grpc.Route(host, context.Method);

        return continuation(request, context);
    }

    public override AsyncClientStreamingCall<TRequest, TResponse> AsyncClientStreamingCall<TRequest, TResponse>(
        ClientInterceptorContext<TRequest, TResponse> context,
        AsyncClientStreamingCallContinuation<TRequest, TResponse> continuation)
    {
        ArgumentNullException.ThrowIfNull(continuation);
        grpc.Route(host, context.Method);

        return continuation(context);
    }

    public override AsyncDuplexStreamingCall<TRequest, TResponse> AsyncDuplexStreamingCall<TRequest, TResponse>(
        ClientInterceptorContext<TRequest, TResponse> context,
        AsyncDuplexStreamingCallContinuation<TRequest, TResponse> continuation)
    {
        ArgumentNullException.ThrowIfNull(continuation);
        grpc.Route(host, context.Method);

        return continuation(context);
    }

    private InProcessCall Start<TRequest, TResponse>(
        InProcessMethod method,
        TRequest request,
        ClientInterceptorContext<TRequest, TResponse> context)
        where TRequest : class
        where TResponse : class
    {
        // The principal this host authenticated, for a client registered as carrying it and for no other.
        ClaimsPrincipal? carried = _carriage.Get(client).CarriesCaller ? _request?.HttpContext?.User : null;

        return method.Start(Payload.Write(context.Method.RequestMarshaller, request), context.Options, host, carried);
    }

    private static async Task<TResponse> ReplyAsync<TRequest, TResponse>(
        InProcessCall call,
        Method<TRequest, TResponse> method) =>
        Payload.Read(method.ResponseMarshaller, await call.Reply);
}
