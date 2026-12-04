using System.Diagnostics;
using Grpc.Core;
using Grpc.Core.Interceptors;

namespace Platform.Composite;

/// <summary>ADR-227's one interceptor, on one client of one host: a call a host here maps never reaches the
/// channel behind it.</summary>
internal sealed class InProcessInterceptor(InProcessGrpc grpc, string host, string client, IServiceProvider caller)
    : Interceptor
{
    public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
        TRequest request,
        ClientInterceptorContext<TRequest, TResponse> context,
        AsyncUnaryCallContinuation<TRequest, TResponse> continuation)
    {
        ArgumentNullException.ThrowIfNull(continuation);

        long started = Stopwatch.GetTimestamp();
        if (grpc.Route(host, context.Method) is not { } method)
        {
            AsyncUnaryCall<TResponse> sent = continuation(request, context);

            return new AsyncUnaryCall<TResponse>(
                SentAsync(sent.ResponseAsync, context.Method, started),
                sent.ResponseHeadersAsync,
                sent.GetStatus,
                sent.GetTrailers,
                sent.Dispose);
        }

        InProcessCall call = Start(method, request, context);

        return new AsyncUnaryCall<TResponse>(
            ReplyAsync(call, context.Method, started),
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

        long started = Stopwatch.GetTimestamp();
        if (grpc.Route(host, context.Method) is not { } method)
        {
            StatusCode status = StatusCode.OK;
            try
            {
                return continuation(request, context);
            }
            catch (Exception thrown)
            {
                status = StatusOf(thrown);

                throw;
            }
            finally
            {
                grpc.Ended(host, context.Method, InProcessGrpc.WireRoute, started, status);
            }
        }

        // Blocked on, as Grpc.Net.Client's own blocking call is.
        return ReplyAsync(Start(method, request, context), context.Method, started).GetAwaiter().GetResult();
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
        InProcessCredentials credentials;
        try
        {
            credentials = grpc.Credentials(host, client, caller);
        }
        catch (Exception thrown)
        {
            // Nothing was kept, so the next call builds the chain again.
            hop.Call.Fail(InProcessCredentials.Unstarted(thrown), []);
            hop.Call.Release();

            return;
        }

        await credentials.SendAsync(hop);
    }

    // Recorded before the caller resumes, so a caller that has its reply finds the call measured.
    private async Task<TResponse> ReplyAsync<TRequest, TResponse>(
        InProcessCall call,
        Method<TRequest, TResponse> method,
        long started)
    {
        try
        {
            return Payload.Read(method.ResponseMarshaller, await call.Reply);
        }
        finally
        {
            grpc.Ended(host, method, InProcessGrpc.InProcessRoute, started, call.Status.StatusCode);
        }
    }

    private async Task<TResponse> SentAsync<TResponse>(Task<TResponse> reply, IMethod called, long started)
    {
        StatusCode status = StatusCode.OK;
        try
        {
            return await reply;
        }
        catch (Exception thrown)
        {
            status = StatusOf(thrown);

            throw;
        }
        finally
        {
            grpc.Ended(host, called, InProcessGrpc.WireRoute, started, status);
        }
    }

    // What Grpc.Net.Client ends a call with: a status, or the caller's own cancellation where the channel throws it.
    private static StatusCode StatusOf(Exception thrown) =>
        thrown switch
        {
            RpcException ended => ended.StatusCode,
            OperationCanceledException => StatusCode.Cancelled,
            _ => StatusCode.Unknown
        };
}
