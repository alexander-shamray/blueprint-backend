using Grpc.Core;
using Grpc.Core.Interceptors;

namespace Platform.Composite;

/// <summary>ADR-227's one interceptor, on one client of one host: a call a host here maps never reaches the
/// channel behind it.</summary>
internal sealed class InProcessInterceptor(InProcessGrpc grpc, string host, string client, IServiceProvider caller)
    : Interceptor
{
    // Built at the first call answered in process, which a host that only ever uses the wire never makes.
    private readonly Lazy<HttpMessageInvoker> _credentials = new(() => InProcessCredentials.Of(client, caller));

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
        InProcessCall call = new(context.Options);
        if (call.Ended)
        {
            call.Release();

            return call;
        }

        Hop hop = new(
            call,
            method,
            Payload.Write(context.Method.RequestMarshaller, request),
            context.Options.Headers,
            host);

        // In this caller's own context, where its credential handlers find the request they forward from
        // (ADR-117); the owner's work leaves it (ADR-227).
        _ = SendAsync(hop);

        return call;
    }

    private async Task SendAsync(Hop hop)
    {
        HttpMessageInvoker credentials;
        try
        {
            credentials = _credentials.Value;
        }
        catch (Exception thrown)
        {
            hop.Call.Fail(
                new Status(StatusCode.Internal, $"No credential for client '{client}' (ADR-231).", thrown),
                []);
            hop.Call.Release();

            return;
        }

        await InProcessCredentials.SendAsync(credentials, hop);
    }

    private static async Task<TResponse> ReplyAsync<TRequest, TResponse>(
        InProcessCall call,
        Method<TRequest, TResponse> method) =>
        Payload.Read(method.ResponseMarshaller, await call.Reply);
}
