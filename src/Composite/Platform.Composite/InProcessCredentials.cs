using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Common.Infrastructure.Identity;
using Grpc.Core;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace Platform.Composite;

/// <summary>One call on its way to its owner, as the client's credential handlers pass it on (ADR-231).</summary>
internal sealed record Hop(
    InProcessCall Call,
    InProcessMethod Method,
    ReadOnlyMemory<byte> Request,
    Metadata? Headers,
    string Caller);

/// <summary>How the owner's side ended a call: the HTTP status its pipeline left, and the call's own.</summary>
internal readonly record struct InProcessAnswer(int Http, StatusCode Status);

/// <summary>The credential a client would have sent over the wire, put on a call answered in process by the
/// handlers that client itself registered (ADR-231).</summary>
/// <remarks>The client's own <see cref="OutboundCredentialAttribute"/> handlers and none of its others, so §9.7's
/// resilience pipeline stays off the path (ADR-227), in front of a last handler that is the owner. One a client
/// of a host, kept by <see cref="InProcessGrpc"/> and disposed with it, however often its channel is rebuilt.</remarks>
internal sealed class InProcessCredentials : IDisposable
{
    // Grpc.Net.Client's text for a call that one of its client's handlers threw out of.
    private const string NotStarted = "Error starting gRPC call.";
    private const string GrpcStatusHeader = "grpc-status";

    private static readonly HttpRequestOptionsKey<Hop> HopKey = new("Platform.Composite.Hop");

    private readonly IServiceScope _scope;
    private readonly HttpMessageInvoker _chain;

    private InProcessCredentials(IServiceScope scope, DelegatingHandler[] marked)
    {
        _scope = scope;

        HttpMessageHandler chain = new Owner();
        foreach (DelegatingHandler handler in marked.Reverse())
        {
            handler.InnerHandler = chain;
            chain = handler;
        }

        _chain = new HttpMessageInvoker(chain, disposeHandler: true);
    }

    /// <summary>The named client's credential handlers, in the order it registered them, over the owner; every
    /// other handler its registrations build is disposed here, and one that throws leaves nothing behind.</summary>
    public static InProcessCredentials Of(string client, IServiceProvider caller)
    {
        // A scope of the chain's own, as IHttpClientFactory gives the handlers it builds, disposed with it.
        IServiceScope scope = caller.GetRequiredService<IServiceScopeFactory>().CreateScope();
        Registered registered = new(client, scope.ServiceProvider);
        try
        {
            HttpClientFactoryOptions options =
                caller.GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>().Get(client);

            foreach (Action<HttpMessageHandlerBuilder> configure in options.HttpMessageHandlerBuilderActions)
                configure(registered);

            ILookup<bool, DelegatingHandler> handlers = registered.AdditionalHandlers.ToLookup(
                handler => handler.GetType().IsDefined(typeof(OutboundCredentialAttribute), inherit: false));

            foreach (DelegatingHandler unmarked in handlers[false])
                unmarked.Dispose();

            return new InProcessCredentials(scope, [.. handlers[true]]);
        }
        catch
        {
            foreach (DelegatingHandler built in registered.AdditionalHandlers)
                built.Dispose();

            scope.Dispose();

            throw;
        }
    }

    /// <summary>Sends <paramref name="hop"/> through the chain to its owner, which ends the call; a handler that
    /// throws ends it as the wire's client ends a call that never started.</summary>
    public async Task SendAsync(Hop hop)
    {
        try
        {
            using HttpRequestMessage carrier = new(
                HttpMethod.Post,
                new UriBuilder(Uri.UriSchemeHttp, hop.Method.Host) { Path = hop.Method.FullName }.Uri);
            carrier.Version = HttpVersion.Version20;
            carrier.Options.Set(HopKey, hop);

            using HttpResponseMessage answered = await _chain.SendAsync(carrier, hop.Call.Cancellation);
        }
        catch (RpcException thrown)
        {
            hop.Call.Fail(thrown.Status, thrown.Trailers);
        }
        catch (OperationCanceledException thrown)
        {
            // A handler's own cancellation; the call's own has already ended it, and this changes nothing.
            hop.Call.Fail(new Status(StatusCode.Cancelled, string.Empty, thrown), []);
        }
        catch (Exception thrown)
        {
            hop.Call.Fail(Unstarted(thrown), []);
        }
        finally
        {
            hop.Call.Release();
        }
    }

    /// <summary>The status of a call that never reached its owner, as Grpc.Net.Client words one.</summary>
    public static Status Unstarted(Exception thrown) =>
        new(Code(thrown), $"{NotStarted} {Described(thrown)}", thrown);

    /// <summary>Each exception of a chain, outermost first, as both gRPC libraries word one in a status.</summary>
    public static string Described(Exception thrown)
    {
        List<string> chain = [];
        for (Exception? each = thrown; each is not null; each = each.InnerException)
            chain.Add($"{each.GetType().Name}: {each.Message}");

        return string.Join(' ', chain);
    }

    public void Dispose()
    {
        // The chain disposes each handler through the one before it: one a registration made is no scope's.
        _chain.Dispose();
        _scope.Dispose();
    }

    // Grpc.Net.Client's reading of a handler's exception: a connection that failed, or a defect.
    private static StatusCode Code(Exception thrown)
    {
        for (Exception? each = thrown; each is not null; each = each.InnerException)
        {
            if (each is SocketException or IOException)
                return StatusCode.Unavailable;
        }

        return StatusCode.Internal;
    }

    /// <summary>The last handler of the chain, which is the owning host and not a connection to it.</summary>
    private sealed class Owner : HttpMessageHandler
    {
        // cancellationToken rather than ct: CA1725 keeps the base parameter name (ADR-019).
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (!request.Options.TryGetValue(HopKey, out Hop? hop))
                throw new InvalidOperationException("A request that is no call answered in process (ADR-231).");

            StringValues authorization =
                request.Headers.TryGetValues(HeaderNames.Authorization, out IEnumerable<string>? sent)
                    ? new StringValues([.. sent])
                    : StringValues.Empty;

            InProcessAnswer answer =
                await hop.Method.AnswerAsync(hop.Call, hop.Request, hop.Headers, hop.Caller, authorization);

            // What §11.5's handler reads a refusal from, where the wire's response carries it.
            HttpResponseMessage response = new((HttpStatusCode)answer.Http) { RequestMessage = request };
            if (answer.Status != StatusCode.OK)
            {
                response.Headers.TryAddWithoutValidation(
                    GrpcStatusHeader,
                    ((int)answer.Status).ToString(CultureInfo.InvariantCulture));
            }

            return response;
        }
    }

    /// <summary>A connection's place in <see cref="Registered"/>, which holds nothing and connects to
    /// nothing.</summary>
    private sealed class Unconnected : HttpMessageHandler
    {
        // cancellationToken rather than ct: CA1725 keeps the base parameter name (ADR-019).
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException("A call answered in process has no connection (ADR-231).");
    }

    /// <summary>What a client's registrations add to, in place of the builder its factory hands them.</summary>
    private sealed class Registered(string name, IServiceProvider services) : HttpMessageHandlerBuilder
    {
        public override string? Name { get; set; } = name;

        // No socket handler is made for a registration to configure, and one a registration sets is left to
        // whoever made it, since nothing here can tell a shared one from a fresh one.
        public override HttpMessageHandler PrimaryHandler { get; set; } = new Unconnected();

        public override IList<DelegatingHandler> AdditionalHandlers { get; } = [];

        public override IServiceProvider Services => services;

        public override HttpMessageHandler Build() =>
            throw new NotSupportedException("A call answered in process has no connection to build (ADR-231).");
    }
}
