extern alias WebBff;

using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using Common.Application;
using Common.Infrastructure.Identity;
using Common.Infrastructure.Outbox;
using Common.Web;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Grpc.Net.ClientFactory;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;
using Xunit;

namespace Platform.Composite.Tests;

/// <summary>A gRPC contract written by hand, so ADR-227's routing is tried against endings no shipped service
/// has: an unhandled throw, a status with trailers, a method that streams, and each way a method is guarded
/// (ADR-231).</summary>
public static class Probe
{
    public const string Service = "probe.Probe";

    /// <summary>State a caller leaves in its execution context, which an owner answering in process must not
    /// find there (ADR-227).</summary>
    public static readonly AsyncLocal<string?> Ambient = new();

    private static readonly Marshaller<StringValue> Text =
        Marshallers.Create(message => message.ToByteArray(), StringValue.Parser.ParseFrom);

    private static readonly Marshaller<BytesValue> Bytes =
        Marshallers.Create(message => message.ToByteArray(), BytesValue.Parser.ParseFrom);

    public static readonly Method<StringValue, StringValue> Do = new(MethodType.Unary, Service, "Do", Text, Text);

    public static readonly Method<StringValue, StringValue> Stream =
        new(MethodType.ServerStreaming, Service, "Stream", Text, Text);

    /// <summary>A method any authenticated caller may call, as a bare <c>[Authorize]</c> leaves one.</summary>
    public static readonly Method<StringValue, StringValue> Guarded =
        new(MethodType.Unary, Service, "Guarded", Text, Text);

    /// <summary>A method a caller needs <see cref="ProbeService.Permission"/> to call (§11.4).</summary>
    public static readonly Method<StringValue, StringValue> Permitted =
        new(MethodType.Unary, Service, "Permitted", Text, Text);

    /// <summary>The owner's half of a method whose two halves are different types of one wire shape, as a
    /// caller's copy of a contract and its owner's are (§4.3).</summary>
    public static readonly Method<BytesValue, BytesValue> Raw = new(MethodType.Unary, Service, "Raw", Bytes, Bytes);

    /// <summary>The caller's half of <see cref="Raw"/>.</summary>
    public static readonly Method<StringValue, StringValue> RawAsText =
        new(MethodType.Unary, Service, "Raw", Text, Text);

    /// <summary>A method the contract's caller knows and no host maps, as one of a host left out is.</summary>
    public static readonly Method<StringValue, StringValue> Absent =
        new(MethodType.Unary, Service, "Absent", Text, Text);

    public static void BindService(ServiceBinderBase binder, ProbeBase? service)
    {
        ArgumentNullException.ThrowIfNull(binder);

        binder.AddMethod(Do, service is null ? null! : service.Do);
        binder.AddMethod(Guarded, service is null ? null! : service.Guarded);
        binder.AddMethod(Permitted, service is null ? null! : service.Permitted);
        binder.AddMethod(Raw, service is null ? null! : service.Raw);
        binder.AddMethod(Stream, service is null ? null! : service.Stream);
    }
}

[BindServiceMethod(typeof(Probe), nameof(Probe.BindService))]
public abstract class ProbeBase
{
    public abstract Task<StringValue> Do(StringValue request, ServerCallContext context);

    public abstract Task<StringValue> Guarded(StringValue request, ServerCallContext context);

    public abstract Task<StringValue> Permitted(StringValue request, ServerCallContext context);

    public abstract Task<BytesValue> Raw(BytesValue request, ServerCallContext context);

    public abstract Task Stream(
        StringValue request,
        IServerStreamWriter<StringValue> replies,
        ServerCallContext context);
}

public sealed class ProbeClient : ClientBase<ProbeClient>
{
    public ProbeClient(CallInvoker invoker)
        : base(invoker)
    {
    }

    private ProbeClient(ClientBaseConfiguration configuration)
        : base(configuration)
    {
    }

    public AsyncUnaryCall<StringValue> DoAsync(string verb, CallOptions options = default) =>
        CallInvoker.AsyncUnaryCall(Probe.Do, null, options, new StringValue { Value = verb });

    public AsyncUnaryCall<StringValue> DoAsync(StringValue request) =>
        CallInvoker.AsyncUnaryCall(Probe.Do, null, default, request);

    public AsyncUnaryCall<StringValue> GuardedAsync(CallOptions options = default) =>
        CallInvoker.AsyncUnaryCall(Probe.Guarded, null, options, new StringValue());

    public AsyncUnaryCall<StringValue> PermittedAsync(CallOptions options = default) =>
        CallInvoker.AsyncUnaryCall(Probe.Permitted, null, options, new StringValue());

    public StringValue Do(string verb) =>
        CallInvoker.BlockingUnaryCall(Probe.Do, null, default, new StringValue { Value = verb });

    public AsyncUnaryCall<StringValue> RawAsync(string text) =>
        CallInvoker.AsyncUnaryCall(Probe.RawAsText, null, default, new StringValue { Value = text });

    public AsyncUnaryCall<StringValue> AbsentAsync() =>
        CallInvoker.AsyncUnaryCall(Probe.Absent, null, default, new StringValue());

    public AsyncServerStreamingCall<StringValue> Stream(string text) =>
        CallInvoker.AsyncServerStreamingCall(Probe.Stream, null, default, new StringValue { Value = text });

    protected override ProbeClient NewInstance(ClientBaseConfiguration configuration) => new(configuration);
}

/// <summary>What the owner's side of a call saw, for a test to read after it.</summary>
public sealed class Seen
{
    public HttpContext? Context { get; set; }

    public TaskCompletionSource Waiting { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Stopped { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>The interceptors a call passed, in the order it passed them.</summary>
public sealed class Trail : List<string>;

public sealed class ProbeInvalidException(string message) : Exception(message);

public sealed class GlobalInterceptor(Trail trail) : Interceptor
{
    public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
        TRequest request,
        ServerCallContext context,
        UnaryServerMethod<TRequest, TResponse> continuation)
    {
        ArgumentNullException.ThrowIfNull(continuation);
        trail.Add("global");

        try
        {
            return await continuation(request, context);
        }
        catch (ProbeInvalidException invalid)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, invalid.Message));
        }
    }
}

public sealed class ServiceInterceptor(Trail trail, string name) : Interceptor
{
    public override Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
        TRequest request,
        ServerCallContext context,
        UnaryServerMethod<TRequest, TResponse> continuation)
    {
        ArgumentNullException.ThrowIfNull(continuation);
        trail.Add(name);

        return continuation(request, context);
    }
}

[Authorize]
public sealed class ProbeService(ICurrentUser user, IHttpContextAccessor accessor, Seen seen, Trail trail) : ProbeBase
{
    public const string Header = "x-probe";

    /// <summary>The source of the span "span" starts: one §13.2 has every host's provider hear.</summary>
    public const string Source = OutboxDispatcher.ActivitySourceName;
    public const string Trailer = "x-reason";

    /// <summary>The permission, and the name of the policy that asks for it.</summary>
    public const string Permission = "probe:read";

    [AllowAnonymous]
    public override async Task<StringValue> Do(StringValue request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        HttpContext http = context.GetHttpContext();
        seen.Context = http;

        switch (request.Value)
        {
            case "say":
                return Reply(
                    $"trail={string.Join('>', trail)};header={context.RequestHeaders.GetValue(Header)};" +
                    $"method={context.Method};unbounded={context.Deadline == DateTime.MaxValue};" +
                    $"path={http.Request.Path};" +
                    $"services={ReferenceEquals(http.RequestServices.GetService<Trail>(), trail)}");

            case "who":
                return Reply(Who(http));

            case "trace":
                return Reply($"{Activity.Current?.TraceId}");

            case "ambient":
                return Reply($"ambient={Probe.Ambient.Value}");

            case "span":
                using (ActivitySource source = new(Source))
                using (Activity? answered = source.StartActivity("answered"))
                    return Reply($"{answered?.SpanId}");

            case "bearer":
                IEnumerable<string> shown = context.RequestHeaders.GetAll("authorization").Select(e => e.Value);

                return Reply($"context={string.Join(',', shown)};request={http.Request.Headers.Authorization}");

            case "subject":
                return Reply(user.Id.ToString("D"));

            case "throw":
                throw new InvalidOperationException("boom", new ArgumentException("inner"));

            case "rpc":
                throw new RpcException(
                    new Status(StatusCode.NotFound, "nothing here"),
                    new Metadata { { Trailer, "gone" } });

            case "status":
                context.Status = new Status(StatusCode.FailedPrecondition, "not yet");
                context.ResponseTrailers.Add(Trailer, "after");

                return Reply("ignored");

            case "null":
                return null!;

            case "invalid":
                throw new ProbeInvalidException("name: is required");

            case "headers":
                await context.WriteResponseHeadersAsync(new Metadata { { Header, "early" } });
                context.ResponseTrailers.Add(Trailer, "late");

                return Reply("sent");

            case "mutate":
                request.Value = "changed";

                return Reply("mutated");

            case "wait":
                seen.Waiting.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, context.CancellationToken);
                }
                finally
                {
                    seen.Stopped.TrySetResult();
                }

                return Reply("never");

            default:
                throw new RpcException(new Status(StatusCode.Unimplemented, request.Value));
        }
    }

    public override Task<StringValue> Guarded(StringValue request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        seen.Context = context.GetHttpContext();

        return Task.FromResult(Reply(Who(seen.Context)));
    }

    [Authorize(Permission)]
    public override Task<StringValue> Permitted(StringValue request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return Task.FromResult(Reply(Who(context.GetHttpContext())));
    }

    [AllowAnonymous]
    public override Task<BytesValue> Raw(BytesValue request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);

        return Task.FromResult(new BytesValue { Value = ByteString.CopyFromUtf8($"{request.Value.ToStringUtf8()}!") });
    }

    [AllowAnonymous]
    public override async Task Stream(
        StringValue request,
        IServerStreamWriter<StringValue> replies,
        ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(replies);

        await replies.WriteAsync(Reply(request.Value));
    }

    // The caller as the owner's own scheme and its ICurrentUser hold it (§11.4).
    private string Who(HttpContext http) =>
        $"authenticated={user.IsAuthenticated};request={http.User.Identity?.IsAuthenticated};" +
        $"subject={(user.IsAuthenticated ? user.Id.ToString("D") : "")};" +
        $"azp={http.User.FindFirst("azp")?.Value};permission={user.HasPermission(Permission)};" +
        $"own={ReferenceEquals(accessor.HttpContext, http)}";

    private static StringValue Reply(string text) => new() { Value = text };
}

/// <summary>A handler that says when it is built and when it is disposed, and does nothing else.</summary>
public class TrackedHandler : DelegatingHandler
{
    private readonly string _name;
    private readonly List<string>? _record;

    public TrackedHandler(string name, List<string>? record)
    {
        _name = name;
        _record = record;
        Note("built");
    }

    protected override void Dispose(bool disposing)
    {
        Note("disposed");
        base.Dispose(disposing);
    }

    private void Note(string what)
    {
        if (_record is null)
            return;

        lock (_record)
        {
            _record.Add($"{what} {_name}");
        }
    }
}

/// <summary>The same, marked as a credential handler is and sending no credential.</summary>
[OutboundCredential]
public sealed class TrackedCredential(List<string>? record) : TrackedHandler("marked", record);

/// <summary>Two hosts of a container each, one mapping <see cref="ProbeService"/> on a loopback HTTP/2 port
/// behind §11.3's own JWT scheme, and one holding its clients, joined as <see cref="CompositeHost.Build"/> joins
/// the hosts it builds.</summary>
public sealed class ProbePair : IAsyncDisposable
{
    public const string CallerName = "caller";
    public const string OwnerName = "owner";

    /// <summary>A client with no credential handler, which sends no token.</summary>
    public const string Plain = "probe";

    /// <summary>A client that presents its host's own token, through §11.5's handler.</summary>
    public const string Own = "probe-own";

    /// <summary>A client that forwards its caller's token, through ADR-117's handler.</summary>
    public const string Carrying = "probe-carrying";

    /// <summary><see cref="Own"/> with a registration that throws while <see cref="BuildFails"/> says so.</summary>
    public const string Flaky = "probe-flaky";

    /// <summary>A client with one unmarked handler and one marked, each recorded in
    /// <see cref="Lifetimes"/>.</summary>
    public const string Tracked = "probe-tracked";

    /// <summary>The client a token of the calling host's own names.</summary>
    public const string OwnClient = "probe-caller";

    private ProbePair(
        IConfigurationRoot configuration,
        InProcessGrpc grpc,
        TestIssuer issuer,
        IssuedTokens tokens,
        List<string> lifetimes,
        StrongBox<bool> buildFails,
        WebApplication owner,
        WebApplication caller)
    {
        Configuration = configuration;
        Grpc = grpc;
        Issuer = issuer;
        Tokens = tokens;
        Lifetimes = lifetimes;
        BuildFails = buildFails;
        Owner = owner;
        Caller = caller;
        Counts = new CallCounts(grpc);
    }

    /// <summary>The issuer the owner trusts.</summary>
    public TestIssuer Issuer { get; }

    /// <summary>The calling host's token source, whose <see cref="IssuedTokens.Issue"/> a test replaces.</summary>
    public IssuedTokens Tokens { get; }

    /// <summary>The subject of the token the calling host presents until a test replaces it.</summary>
    public Guid Account { get; } = Guid.CreateVersion7();

    /// <summary>What became of each handler <see cref="Tracked"/>'s registrations built for a chain ADR-231
    /// runs in process, in order.</summary>
    public List<string> Lifetimes { get; }

    /// <summary>While true, a registration of <see cref="Flaky"/>'s throws when its handlers are built.</summary>
    public StrongBox<bool> BuildFails { get; }

    public IConfigurationRoot Configuration { get; }

    public InProcessGrpc Grpc { get; }

    public WebApplication Owner { get; }

    public WebApplication Caller { get; }

    public CallCounts Counts { get; }

    public Seen Seen => Owner.Services.GetRequiredService<Seen>();

    public static async Task<ProbePair> StartAsync(bool detailedErrors = false, bool started = true)
    {
        IConfigurationRoot configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();
        InProcessGrpc grpc = new(configuration);

        // No file's settings: this output holds a host's own appsettings.json, with the ports it listens on.
        WebApplicationBuilder owning = WebApplication.CreateBuilder();
        owning.Configuration.Sources.Clear();
        owning.WebHost.ConfigureKestrel(
            kestrel => kestrel.Listen(IPAddress.Loopback, 0, listen => listen.Protocols = HttpProtocols.Http2));
        owning.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                [AuthenticationExtensions.AuthorityKey] = TestIssuer.Name,
                [ObservabilityExtensions.ServiceNameKey] = OwnerName
            });

        // Common.Web's own registration, so what refuses a token here is what refuses it in a shipped host.
        TestIssuer issuer = new();
        owning.AddJwtAuthentication();
        issuer.Trust(owning.Services);
        owning.Services
            .AddAuthorizationBuilder()
            .AddPolicy(ProbeService.Permission, policy => policy.RequirePermission(ProbeService.Permission));

        owning.Services.AddHttpContextAccessor();
        owning.Services.AddScoped<ICurrentUser, HttpContextCurrentUser>();
        owning.Services.AddSingleton<Seen>();
        owning.Services.AddScoped<Trail>();
        owning.Services.AddGrpc(o =>
        {
            o.Interceptors.Add<GlobalInterceptor>();
            o.EnableDetailedErrors = detailedErrors;
        });
        owning.Services.AddGrpc().AddServiceOptions<ProbeService>(o =>
        {
            o.Interceptors.Add<ServiceInterceptor>("first");
            o.Interceptors.Add<ServiceInterceptor>("second");
        });
        grpc.Join(OwnerName, owning.Services);

        WebApplication owner = owning.Build();
        owner.MapGrpcService<ProbeService>();

        // A port is known only once Kestrel has bound it, so an owner that is not started has none to give.
        Uri address = new("http://127.0.0.1:1");
        if (started)
        {
            await owner.StartAsync(TestContext.Current.CancellationToken);
            IServer server = owner.Services.GetRequiredService<IServer>();
            address = new Uri(server.Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        }

        WebApplicationBuilder calling = WebApplication.CreateBuilder();
        calling.Configuration.Sources.Clear();
        calling.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { [ObservabilityExtensions.ServiceNameKey] = CallerName });
        calling.Services.AddHttpContextAccessor();

        IssuedTokens tokens = new(() => string.Empty);
        calling.Services.AddSingleton<ITokenCache>(tokens);
        // The scope alone: §11.5's handler reads nothing else, and IssuedTokens presents no secret.
        calling.Services.AddSingleton(
            Options.Create(new ServiceIdentityOptions { Scope = AuthenticationExtensions.Audience }));
        calling.Services.AddTransient<ClientCredentialsHandler>();

        // The BFF's own handler, which is internal to it and is the code ADR-231 runs in process.
        System.Type forwarding = typeof(WebBff::Web.Bff.NotificationsHop).Assembly
            .GetType("Web.Bff.CallerTokenHandler", throwOnError: true)!;

        calling.Services
            .AddGrpcClient<ProbeClient>(Carrying, o => o.Address = address)
            .AddHttpMessageHandler(
                services => (DelegatingHandler)ActivatorUtilities.CreateInstance(services, forwarding));
        calling.Services
            .AddGrpcClient<ProbeClient>(Own, o => o.Address = address)
            .AddHttpMessageHandler<ClientCredentialsHandler>();

        StrongBox<bool> buildFails = new();
        calling.Services
            .AddGrpcClient<ProbeClient>(Flaky, o => o.Address = address)
            .AddHttpMessageHandler<ClientCredentialsHandler>();
        calling.Services.Configure<HttpClientFactoryOptions>(
            Flaky,
            client => client.HttpMessageHandlerBuilderActions.Add(_ =>
            {
                if (buildFails.Value)
                    throw new InvalidOperationException("no handlers today");
            }));

        // Only what the composite host's own builder is handed, and not what the client factory builds beside it.
        List<string> lifetimes = [];
        calling.Services.AddGrpcClient<ProbeClient>(Tracked, o => o.Address = address);
        calling.Services.Configure<HttpClientFactoryOptions>(
            Tracked,
            client => client.HttpMessageHandlerBuilderActions.Add(builder =>
            {
                List<string>? record = builder.GetType().Assembly == typeof(InProcessGrpc).Assembly ? lifetimes : null;
                builder.AdditionalHandlers.Add(new TrackedHandler("unmarked", record));
                builder.AdditionalHandlers.Add(new TrackedCredential(record));
            }));

        // Last, so it is the one an injected ProbeClient is.
        calling.Services.AddGrpcClient<ProbeClient>(Plain, o => o.Address = address);
        grpc.Join(CallerName, calling.Services);

        WebApplication caller = calling.Build();
        grpc.Map([new(CallerName, caller), new(OwnerName, owner)]);

        ProbePair pair = new(configuration, grpc, issuer, tokens, lifetimes, buildFails, owner, caller);
        tokens.Issue = () => issuer.Token(pair.Account, OwnClient);

        return pair;
    }

    /// <summary>The caller's client by its registered name, answered in process or over the wire as asked.</summary>
    public ProbeClient Client(bool inProcess, string name = Plain)
    {
        Configuration[InProcessGrpc.EnabledKey] = inProcess.ToString(CultureInfo.InvariantCulture);

        return Caller.Services.GetRequiredService<GrpcClientFactory>().CreateClient<ProbeClient>(name);
    }

    public async ValueTask DisposeAsync()
    {
        Counts.Dispose();
        await Caller.DisposeAsync();
        await Owner.DisposeAsync();
        Grpc.Dispose();
        Issuer.Dispose();
    }
}
