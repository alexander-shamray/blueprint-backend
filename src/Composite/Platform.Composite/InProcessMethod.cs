using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using Grpc.AspNetCore.Server;
using Grpc.AspNetCore.Server.Model;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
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

    /// <summary>Answers <paramref name="call"/> in the owner's scope, behind the owner's own authentication
    /// and authorisation of <paramref name="authorization"/> (ADR-231), and says how it ended.</summary>
    internal abstract Task<InProcessAnswer> AnswerAsync(
        InProcessCall call,
        ReadOnlyMemory<byte> request,
        Metadata? headers,
        string caller,
        StringValues authorization);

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

        internal override Task<InProcessAnswer> AnswerAsync(
            InProcessCall call,
            ReadOnlyMemory<byte> request,
            Metadata? headers,
            string caller,
            StringValues authorization) =>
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

    // The header's name as Metadata keeps every key, in lower case.
    private const string AuthorizationKey = "authorization";

    private readonly WebApplication _owner;
    private readonly Endpoint _endpoint;
    private readonly Method<TRequest, TResponse> _method;
    private readonly UnaryServerMethod<TService, TRequest, TResponse> _implementation;
    private readonly Lazy<Served> _served;
    private readonly string _answers;

    public UnaryMethod(string host, WebApplication owner, Endpoint endpoint, GrpcMethodMetadata mapped)
        : base(host, mapped)
    {
        _owner = owner;
        _answers = SpanHost.NameOf(owner);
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

    internal override Task<InProcessAnswer> AnswerAsync(
        InProcessCall call,
        ReadOnlyMemory<byte> request,
        Metadata? headers,
        string caller,
        StringValues authorization)
    {
        // An execution context of the owner's own, as a request off the wire has: the caller's ambient state,
        // its HttpContext among it, stays the caller's. The trace is the one thing carried (ADR-227), and what
        // the owner starts in it is the owner's (ADR-237).
        Activity? trace = Activity.Current;
        Task<InProcessAnswer> Work() => AnswerAsync(call, request, headers, caller, authorization, trace);

        if (ExecutionContext.IsFlowSuppressed())
            return Task.Run(Work, CancellationToken.None);

        using (ExecutionContext.SuppressFlow())
            return Task.Run(Work, CancellationToken.None);
    }

    private async Task<InProcessAnswer> AnswerAsync(
        InProcessCall call,
        ReadOnlyMemory<byte> request,
        Metadata? headers,
        string caller,
        StringValues authorization,
        Activity? trace)
    {
        Activity.Current = trace;
        SpanHost.Enter(_answers);
        Metadata trailers = [];

        try
        {
            // What a refused connection is on the wire: a host not yet started, or on its way down.
            IHostApplicationLifetime life = _owner.Lifetime;
            if (!life.ApplicationStarted.IsCancellationRequested || life.ApplicationStopping.IsCancellationRequested)
            {
                call.Fail(new GrpcStatus(StatusCode.Unavailable, $"Host '{Host}' is not running."), trailers);

                return new InProcessAnswer(StatusCodes.Status200OK, StatusCode.Unavailable);
            }

            Served served = _served.Value;
            await using AsyncServiceScope scope = _owner.Services.CreateAsyncScope();

            // One set of headers for the request and for the call context, as the wire's server reads both from
            // the one request it received.
            Metadata sent = Sent(headers, authorization);
            DefaultHttpContext http = Request(scope.ServiceProvider, sent, call.Cancellation);
            InProcessCallContext context = new(call, http, FullName, Host, $"in-process:{caller}", sent);
            trailers = context.ResponseTrailers;

            Invocation invocation = new(context, request);
            http.Features.Set(invocation);

            // Set for the owner's ICurrentUser (§11.4) and cleared after, in the context the owner's work has.
            served.Accessor?.HttpContext = http;
            try
            {
                await served.Admitted(http);
            }
            finally
            {
                served.Accessor?.HttpContext = null;
            }

            if (!invocation.Reached)
            {
                // The owner's authentication or authorisation answered, with an HTTP status and no gRPC one
                // (ADR-231).
                GrpcStatus refused = Refusal(http.Response.StatusCode);
                call.Fail(refused, trailers);

                return new InProcessAnswer(http.Response.StatusCode, refused.StatusCode);
            }

            if (context.Status.StatusCode == StatusCode.OK)
                call.Succeed(Payload.Write(_method.ResponseMarshaller, invocation.Reply!), trailers);
            else
                call.Fail(context.Status, trailers);

            return new InProcessAnswer(StatusCodes.Status200OK, context.Status.StatusCode);
        }
        catch (RpcException thrown)
        {
            foreach (Metadata.Entry trailer in thrown.Trailers)
                trailers.Add(trailer);

            call.Fail(new GrpcStatus(thrown.StatusCode, thrown.Status.Detail), trailers);

            return new InProcessAnswer(StatusCodes.Status200OK, thrown.StatusCode);
        }
        catch (Exception thrown)
        {
            ILogger log = _owner.Services.GetRequiredService<ILoggerFactory>().CreateLogger<InProcessGrpc>();
            if (thrown is OperationCanceledException && call.Cancellation.IsCancellationRequested)
                InProcessLog.Cancelled(log, FullName);
            else
                InProcessLog.Failed(log, FullName, thrown);

            string detail = _served.IsValueCreated && _served.Value.DetailedErrors
                ? $"{Unhandled} {InProcessCredentials.Described(thrown)}"
                : Unhandled;

            call.Fail(new GrpcStatus(StatusCode.Unknown, detail), trailers);

            return new InProcessAnswer(StatusCodes.Status200OK, StatusCode.Unknown);
        }
    }

    // Grpc.Net.Client's reading of a response that is no gRPC one, which is what a challenge and a forbid are.
    private static GrpcStatus Refusal(int http) =>
        new(
            http switch
            {
                StatusCodes.Status401Unauthorized => StatusCode.Unauthenticated,
                StatusCodes.Status403Forbidden => StatusCode.PermissionDenied,
                _ => StatusCode.Unknown
            },
            $"Bad gRPC response. HTTP status code: {http.ToString(CultureInfo.InvariantCulture)}");

    // The call's metadata with the credential the client's own handler chose over anything the metadata said,
    // as that handler overwrites the header on the wire; a copy, so the caller's own is not touched (ADR-231).
    private static Metadata Sent(Metadata? headers, StringValues authorization)
    {
        if (authorization.Count == 0)
            return headers ?? [];

        Metadata sent = [];
        foreach (Metadata.Entry header in headers ?? [])
        {
            if (header.Key != AuthorizationKey)
                sent.Add(header);
        }

        foreach (string? value in authorization)
            sent.Add(AuthorizationKey, value ?? string.Empty);

        return sent;
    }

    private DefaultHttpContext Request(IServiceProvider services, Metadata headers, CancellationToken aborted)
    {
        DefaultHttpContext http = new() { RequestServices = services, RequestAborted = aborted };
        http.Request.Method = HttpMethods.Post;
        http.Request.Scheme = Uri.UriSchemeHttp;
        http.Request.Host = new HostString(Host);
        http.Request.Path = FullName;
        http.Request.Protocol = HttpProtocol.Http2;
        http.Request.ContentType = "application/grpc";
        http.SetEndpoint(_endpoint);

        // The owner's scheme makes the principal of the Authorization among them (ADR-231).
        foreach (Metadata.Entry header in headers)
        {
            if (!header.IsBinary)
                http.Request.Headers.Append(header.Key, header.Value);
        }

        return http;
    }

    // The owner's authentication and authorisation, then its global interceptors and this service's, outermost
    // first, around the service class.
    private Served Serve()
    {
        IServiceProvider services = _owner.Services;
        GrpcServiceOptions global = services.GetRequiredService<IOptions<GrpcServiceOptions>>().Value;
        GrpcServiceOptions<TService> own = services.GetRequiredService<IOptions<GrpcServiceOptions<TService>>>().Value;

        UnaryServerMethod<TRequest, TResponse> pipeline = InvokeAsync;
        foreach (InterceptorRegistration registration in global.Interceptors.Concat(own.Interceptors).Reverse())
            pipeline = Through(services, registration, pipeline);

        return new Served(
            Admission(services, http => ReachedAsync(pipeline, http)),
            services.GetService<IHttpContextAccessor>(),
            own.EnableDetailedErrors ?? global.EnableDetailedErrors ?? false);
    }

    // The two middlewares a WebApplication runs in front of an endpoint whenever their services are registered,
    // built over the owner's own services and run against the endpoint the owner mapped (ADR-231).
    private RequestDelegate Admission(IServiceProvider services, RequestDelegate reached)
    {
        RequestDelegate admitted = reached;

        if (services.GetService<IAuthorizationHandlerProvider>() is not null)
        {
            admitted = new AuthorizationMiddleware(
                admitted,
                services.GetRequiredService<IAuthorizationPolicyProvider>(),
                services,
                services.GetRequiredService<ILogger<AuthorizationMiddleware>>()).Invoke;
        }
        else if (_endpoint.Metadata.GetMetadata<IAuthorizeData>() is not null ||
            _endpoint.Metadata.GetMetadata<AuthorizationPolicy>() is not null)
        {
            // Closed, as the wire's endpoint middleware is to an endpoint guarded by nothing that ran.
            admitted = _ => throw new InvalidOperationException(
                $"{FullName} carries authorisation metadata and host '{Host}' registers no authorisation (ADR-231).");
        }

        if (services.GetService<IAuthenticationSchemeProvider>() is { } schemes)
            admitted = new AuthenticationMiddleware(admitted, schemes).Invoke;

        return admitted;
    }

    private async Task ReachedAsync(UnaryServerMethod<TRequest, TResponse> pipeline, HttpContext http)
    {
        Invocation invocation = http.Features.GetRequiredFeature<Invocation>();
        invocation.Reached = true;

        invocation.Reply =
            await pipeline(Payload.Read(_method.RequestMarshaller, invocation.Request), invocation.Context) ??
            throw new RpcException(new GrpcStatus(StatusCode.Cancelled, NoMessage));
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

    private sealed record Served(RequestDelegate Admitted, IHttpContextAccessor? Accessor, bool DetailedErrors);

    /// <summary>One call on the owner's request, where the owner's middleware hands it on or does not.</summary>
    private sealed class Invocation(InProcessCallContext context, ReadOnlyMemory<byte> request)
    {
        public InProcessCallContext Context { get; } = context;

        public ReadOnlyMemory<byte> Request { get; } = request;

        /// <summary>Whether the owner's authorisation let the call through to the service class.</summary>
        public bool Reached { get; set; }

        public TResponse? Reply { get; set; }
    }
}

internal static partial class InProcessLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Error when executing service method '{Method}' in process.")]
    public static partial void Failed(ILogger logger, string method, Exception thrown);

    [LoggerMessage(Level = LogLevel.Information, Message = "Service method '{Method}' cancelled in process.")]
    public static partial void Cancelled(ILogger logger, string method);
}
