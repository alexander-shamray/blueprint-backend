using System.Diagnostics;
using System.Globalization;
using System.Net;
using Common.Application;
using Common.Web;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Grpc.Net.ClientFactory;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Platform.Composite.Tests;

/// <summary>A gRPC contract written by hand, so ADR-227's routing is tried against endings no shipped service
/// has: an unhandled throw, a status with trailers, a method that streams.</summary>
public static class Probe
{
    public const string Service = "probe.Probe";

    private static readonly Marshaller<StringValue> Text =
        Marshallers.Create(message => message.ToByteArray(), StringValue.Parser.ParseFrom);

    private static readonly Marshaller<BytesValue> Bytes =
        Marshallers.Create(message => message.ToByteArray(), BytesValue.Parser.ParseFrom);

    public static readonly Method<StringValue, StringValue> Do = new(MethodType.Unary, Service, "Do", Text, Text);

    public static readonly Method<StringValue, StringValue> Stream =
        new(MethodType.ServerStreaming, Service, "Stream", Text, Text);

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
        binder.AddMethod(Raw, service is null ? null! : service.Raw);
        binder.AddMethod(Stream, service is null ? null! : service.Stream);
    }
}

[BindServiceMethod(typeof(Probe), nameof(Probe.BindService))]
public abstract class ProbeBase
{
    public abstract Task<StringValue> Do(StringValue request, ServerCallContext context);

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

public sealed class ProbeService(ICurrentUser user, IHttpContextAccessor accessor, Seen seen, Trail trail) : ProbeBase
{
    public const string Header = "x-probe";
    public const string Trailer = "x-reason";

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
                string? client = http.User.FindFirst("azp")?.Value;

                return Reply(
                    $"authenticated={user.IsAuthenticated};request={http.User.Identity?.IsAuthenticated};" +
                    $"subject={(user.IsAuthenticated ? user.Id.ToString("D") : "")};azp={client};" +
                    $"own={ReferenceEquals(accessor.HttpContext, http)};trace={Activity.Current?.TraceId}");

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

    public override Task<BytesValue> Raw(BytesValue request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);

        return Task.FromResult(new BytesValue { Value = ByteString.CopyFromUtf8($"{request.Value.ToStringUtf8()}!") });
    }

    public override async Task Stream(
        StringValue request,
        IServerStreamWriter<StringValue> replies,
        ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(replies);

        await replies.WriteAsync(Reply(request.Value));
    }

    private static StringValue Reply(string text) => new() { Value = text };
}

/// <summary>Two hosts of a container each, one mapping <see cref="ProbeService"/> on a loopback HTTP/2 port and
/// one holding its clients, joined as <see cref="CompositeHost.Build"/> joins the hosts it builds.</summary>
public sealed class ProbePair : IAsyncDisposable
{
    public const string CallerName = "caller";
    public const string OwnerName = "owner";

    /// <summary>A client registered as its host's own, which carries no caller.</summary>
    public const string Plain = "probe";

    /// <summary>A client registered as carrying its caller (ADR-117).</summary>
    public const string Carrying = "probe-carrying";

    private ProbePair(IConfigurationRoot configuration, InProcessGrpc grpc, WebApplication owner, WebApplication caller)
    {
        Configuration = configuration;
        Grpc = grpc;
        Owner = owner;
        Caller = caller;
        Counts = new CallCounts(grpc);
    }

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
        calling.Services.AddHttpContextAccessor();
        calling.Services.AddGrpcClient<ProbeClient>(Plain, o => o.Address = address);
        calling.Services.AddGrpcClient<ProbeClient>(Carrying, o => o.Address = address).CarriesCaller();
        grpc.Join(CallerName, calling.Services);

        WebApplication caller = calling.Build();
        grpc.Map([new(CallerName, caller), new(OwnerName, owner)]);

        return new ProbePair(configuration, grpc, owner, caller);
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
    }
}
