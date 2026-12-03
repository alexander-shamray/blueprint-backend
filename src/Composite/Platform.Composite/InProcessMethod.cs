using System.Diagnostics;
using System.Reflection;
using System.Security.Claims;
using Grpc.AspNetCore.Server;
using Grpc.AspNetCore.Server.Model;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.Extensions.Options;
using GrpcStatus = Grpc.Core.Status;

namespace Platform.Composite;

/// <summary>One gRPC method a host in this process maps, as that host's own endpoint declares it (ADR-227).</summary>
public abstract class InProcessMethod
{
    private protected InProcessMethod(string host, GrpcMethodMetadata mapped)
    {
        Host = host;
        ServiceType = mapped.ServiceType;
        Method = mapped.Method;
    }

    /// <summary>The owning host, by its name in <see cref="HostTable"/>.</summary>
    public string Host { get; }

    /// <summary>The class the owner mapped, which answers the call.</summary>
    public Type ServiceType { get; }

    public IMethod Method { get; }

    public string FullName => Method.FullName;

    /// <summary>Whether a call is answered in process; a method of any other shape goes over the wire.</summary>
    public abstract bool Answerable { get; }

    internal abstract InProcessCall Start(
        ReadOnlyMemory<byte> request,
        CallOptions options,
        string caller,
        ClaimsPrincipal? carried);

    internal static InProcessMethod Of(string host, WebApplication owner, Endpoint endpoint, GrpcMethodMetadata mapped)
    {
        Type? messages = mapped.Method.GetType();
        while (messages is not null && !IsMethod(messages))
            messages = messages.BaseType;

        if (mapped.Method.Type != MethodType.Unary || messages is null)
            return new Unanswered(host, mapped);

        Type closed = typeof(UnaryMethod<,,>).MakeGenericType([mapped.ServiceType, .. messages.GetGenericArguments()]);

        return (InProcessMethod)Activator.CreateInstance(closed, host, owner, endpoint, mapped)!;
    }

    private static bool IsMethod(Type type) =>
        type.IsConstructedGenericType && type.GetGenericTypeDefinition() == typeof(Method<,>);

    private sealed class Unanswered(string host, GrpcMethodMetadata mapped) : InProcessMethod(host, mapped)
    {
        public override bool Answerable => false;

        internal override InProcessCall Start(
            ReadOnlyMemory<byte> request,
            CallOptions options,
            string caller,
            ClaimsPrincipal? carried) =>
            throw new NotSupportedException($"{FullName} is not a unary method, and goes over the wire (ADR-227).");
    }
}

/// <summary>A unary method, invoked as <c>Grpc.AspNetCore.Server</c> invokes it: the owner's activators, its
/// interceptors in order, then the service class's own override.</summary>
internal sealed class UnaryMethod<TService, TRequest, TResponse> : InProcessMethod
    where TService : class
    where TRequest : class
    where TResponse : class
{
    // The two texts Grpc.AspNetCore.Server answers with, which a caller sees as the status detail.
    private const string Unhandled = "Exception was thrown by handler.";
    private const string NoMessage = "No message returned from method.";

    private readonly WebApplication _owner;
    private readonly Endpoint _endpoint;
    private readonly Method<TRequest, TResponse> _method;
    private readonly UnaryServerMethod<TService, TRequest, TResponse> _implementation;
    private readonly Lazy<Served> _served;

    public UnaryMethod(string host, WebApplication owner, Endpoint endpoint, GrpcMethodMetadata mapped)
        : base(host, mapped)
    {
        _owner = owner;
        _endpoint = endpoint;
        _method = (Method<TRequest, TResponse>)mapped.Method;

        // The public override the generated base declares, which is the member the server's own binder takes.
        MethodInfo implementation =
            typeof(TService).GetMethod(
                _method.Name,
                BindingFlags.Public | BindingFlags.Instance,
                [typeof(TRequest), typeof(ServerCallContext)]) ??
            throw new InvalidOperationException(
                $"{typeof(TService)} has no public {_method.Name}({typeof(TRequest).Name}, ServerCallContext), which " +
                $"host '{host}' maps as {_method.FullName} (ADR-227).");

        _implementation = implementation.CreateDelegate<UnaryServerMethod<TService, TRequest, TResponse>>();
        _served = new Lazy<Served>(Serve);
    }

    public override bool Answerable => true;

    internal override InProcessCall Start(
        ReadOnlyMemory<byte> request,
        CallOptions options,
        string caller,
        ClaimsPrincipal? carried)
    {
        InProcessCall call = new(options);
        if (call.Ended)
        {
            call.Release();

            return call;
        }

        // An execution context of the owner's own, as a request off the wire has: the caller's ambient state,
        // its HttpContext among it, stays the caller's. The trace is the one thing carried (ADR-227).
        Activity? trace = Activity.Current;
        Task Work() => AnswerAsync(call, request, options.Headers, caller, carried, trace);

        if (ExecutionContext.IsFlowSuppressed())
        {
            _ = Task.Run(Work, CancellationToken.None);

            return call;
        }

        using (ExecutionContext.SuppressFlow())
            _ = Task.Run(Work, CancellationToken.None);

        return call;
    }

    private async Task AnswerAsync(
        InProcessCall call,
        ReadOnlyMemory<byte> request,
        Metadata? headers,
        string caller,
        ClaimsPrincipal? carried,
        Activity? trace)
    {
        Activity.Current = trace;
        Metadata trailers = [];

        try
        {
            // What a refused connection is on the wire: a host not yet started, or on its way down.
            IHostApplicationLifetime life = _owner.Lifetime;
            if (!life.ApplicationStarted.IsCancellationRequested || life.ApplicationStopping.IsCancellationRequested)
            {
                call.Fail(new GrpcStatus(StatusCode.Unavailable, $"Host '{Host}' is not running."), trailers);

                return;
            }

            Served served = _served.Value;
            await using AsyncServiceScope scope = _owner.Services.CreateAsyncScope();

            DefaultHttpContext http = Request(scope.ServiceProvider, headers, carried, call.Cancellation);
            InProcessCallContext context = new(call, http, FullName, Host, $"in-process:{caller}", headers ?? []);
            trailers = context.ResponseTrailers;

            // Set for the owner's ICurrentUser (§11.4) and cleared after, in the context the owner's work has.
            served.Accessor?.HttpContext = http;
            try
            {
                TResponse reply = await served.Pipeline(Payload.Read(_method.RequestMarshaller, request), context) ??
                    throw new RpcException(new GrpcStatus(StatusCode.Cancelled, NoMessage));

                if (context.Status.StatusCode == StatusCode.OK)
                    call.Succeed(Payload.Write(_method.ResponseMarshaller, reply), trailers);
                else
                    call.Fail(context.Status, trailers);
            }
            finally
            {
                served.Accessor?.HttpContext = null;
            }
        }
        catch (RpcException thrown)
        {
            foreach (Metadata.Entry trailer in thrown.Trailers)
                trailers.Add(trailer);

            call.Fail(new GrpcStatus(thrown.StatusCode, thrown.Status.Detail), trailers);
        }
        catch (Exception thrown)
        {
            ILogger log = _owner.Services.GetRequiredService<ILoggerFactory>().CreateLogger<InProcessGrpc>();
            if (thrown is OperationCanceledException && call.Cancellation.IsCancellationRequested)
                InProcessLog.Cancelled(log, FullName);
            else
                InProcessLog.Failed(log, FullName, thrown);

            string detail = _served.IsValueCreated && _served.Value.DetailedErrors
                ? $"{Unhandled} {Described(thrown)}"
                : Unhandled;

            call.Fail(new GrpcStatus(StatusCode.Unknown, detail), trailers);
        }
        finally
        {
            call.Release();
        }
    }

    private DefaultHttpContext Request(
        IServiceProvider services,
        Metadata? headers,
        ClaimsPrincipal? carried,
        CancellationToken aborted)
    {
        DefaultHttpContext http = new() { RequestServices = services, RequestAborted = aborted };
        http.Request.Method = HttpMethods.Post;
        http.Request.Scheme = Uri.UriSchemeHttp;
        http.Request.Host = new HostString(Host);
        http.Request.Path = FullName;
        http.Request.Protocol = HttpProtocol.Http2;
        http.Request.ContentType = "application/grpc";
        http.SetEndpoint(_endpoint);

        foreach (Metadata.Entry header in headers ?? [])
        {
            if (!header.IsBinary)
                http.Request.Headers.Append(header.Key, header.Value);
        }

        // Anonymous unless the client carries its caller, and then the principal the calling host
        // authenticated and nothing a header says (ADR-227).
        if (carried is not null)
            http.User = carried;

        return http;
    }

    // The owner's global interceptors, then this service's, outermost first, around the service class.
    private Served Serve()
    {
        IServiceProvider services = _owner.Services;
        GrpcServiceOptions global = services.GetRequiredService<IOptions<GrpcServiceOptions>>().Value;
        GrpcServiceOptions<TService> own = services.GetRequiredService<IOptions<GrpcServiceOptions<TService>>>().Value;

        UnaryServerMethod<TRequest, TResponse> pipeline = InvokeAsync;
        foreach (InterceptorRegistration registration in global.Interceptors.Concat(own.Interceptors).Reverse())
            pipeline = Through(services, registration, pipeline);

        return new Served(
            pipeline,
            services.GetService<IHttpContextAccessor>(),
            own.EnableDetailedErrors ?? global.EnableDetailedErrors ?? false);
    }

    private static UnaryServerMethod<TRequest, TResponse> Through(
        IServiceProvider owner,
        InterceptorRegistration registration,
        UnaryServerMethod<TRequest, TResponse> next)
    {
        IGrpcInterceptorActivator activator = (IGrpcInterceptorActivator)owner.GetRequiredService(
            typeof(IGrpcInterceptorActivator<>).MakeGenericType(registration.Type));

        return async (request, context) =>
        {
            GrpcActivatorHandle<Interceptor> handle =
                activator.Create(context.GetHttpContext().RequestServices, registration);
            try
            {
                return await handle.Instance.UnaryServerHandler(request, context, next);
            }
            finally
            {
                await activator.ReleaseAsync(handle);
            }
        };
    }

    private async Task<TResponse> InvokeAsync(TRequest request, ServerCallContext context)
    {
        IServiceProvider services = context.GetHttpContext().RequestServices;
        IGrpcServiceActivator<TService> activator = services.GetRequiredService<IGrpcServiceActivator<TService>>();
        GrpcActivatorHandle<TService> handle = activator.Create(services);
        try
        {
            return await _implementation(handle.Instance, request, context);
        }
        finally
        {
            await activator.ReleaseAsync(handle);
        }
    }

    // Grpc.AspNetCore.Server's text under EnableDetailedErrors: each exception of the chain, outermost first.
    private static string Described(Exception thrown)
    {
        List<string> chain = [];
        for (Exception? each = thrown; each is not null; each = each.InnerException)
            chain.Add($"{each.GetType().Name}: {each.Message}");

        return string.Join(' ', chain);
    }

    private sealed record Served(
        UnaryServerMethod<TRequest, TResponse> Pipeline,
        IHttpContextAccessor? Accessor,
        bool DetailedErrors);
}

internal static partial class InProcessLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Error when executing service method '{Method}' in process.")]
    public static partial void Failed(ILogger logger, string method, Exception thrown);

    [LoggerMessage(Level = LogLevel.Information, Message = "Service method '{Method}' cancelled in process.")]
    public static partial void Cancelled(ILogger logger, string method);
}
