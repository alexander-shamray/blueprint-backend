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
/// resilience pipeline stays off the path (ADR-227): the token is fetched, cached, forwarded and evicted by the
/// code the wire runs, in front of a last handler that is the owner.</remarks>
internal static class InProcessCredentials
{
    // Grpc.Net.Client's text for a call that one of its client's handlers threw out of.
    private const string NotStarted = "Error starting gRPC call.";
    private const string GrpcStatusHeader = "grpc-status";

    private static readonly HttpRequestOptionsKey<Hop> HopKey = new("Platform.Composite.Hop");

    /// <summary>The named client's credential handlers, in the order it registered them, over the owner.</summary>
    public static HttpMessageInvoker Of(string client, IServiceProvider caller)
    {
        // A scope the chain keeps for as long as its channel lives, as IHttpClientFactory keeps one a handler.
        IServiceProvider services = caller.GetRequiredService<IServiceScopeFactory>().CreateScope().ServiceProvider;

        Registered registered = new(client, services);
        HttpClientFactoryOptions options =
            caller.GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>().Get(client);

        foreach (Action<HttpMessageHandlerBuilder> configure in options.HttpMessageHandlerBuilderActions)
            configure(registered);

        HttpMessageHandler chain = new Owner();
        foreach (DelegatingHandler handler in registered.AdditionalHandlers.Reverse())
        {
            if (!handler.GetType().IsDefined(typeof(OutboundCredentialAttribute), inherit: false))
                continue;

            handler.InnerHandler = chain;
            chain = handler;
        }

        return new HttpMessageInvoker(chain, disposeHandler: false);
    }

    /// <summary>Sends <paramref name="hop"/> through <paramref name="credentials"/> to its owner, which ends the
    /// call; a handler that throws ends it as the wire's client ends a call that never started.</summary>
    public static async Task SendAsync(HttpMessageInvoker credentials, Hop hop)
    {
        try
        {
            using HttpRequestMessage carrier = new(
                HttpMethod.Post,
                new UriBuilder(Uri.UriSchemeHttp, hop.Method.Host) { Path = hop.Method.FullName }.Uri);
            carrier.Version = HttpVersion.Version20;
            carrier.Options.Set(HopKey, hop);

            using HttpResponseMessage answered = await credentials.SendAsync(carrier, hop.Call.Cancellation);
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
            hop.Call.Fail(new Status(Code(thrown), $"{NotStarted} {Described(thrown)}", thrown), []);
        }
        finally
        {
            hop.Call.Release();
        }
    }

    /// <summary>Each exception of a chain, outermost first, as both gRPC libraries word one in a status.</summary>
    public static string Described(Exception thrown)
    {
        List<string> chain = [];
        for (Exception? each = thrown; each is not null; each = each.InnerException)
            chain.Add($"{each.GetType().Name}: {each.Message}");

        return string.Join(' ', chain);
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

    /// <summary>What a client's registrations add to, in place of the builder its factory hands them.</summary>
    private sealed class Registered(string name, IServiceProvider services) : HttpMessageHandlerBuilder
    {
        private HttpMessageHandler? _primary;

        public override string? Name { get; set; } = name;

        // Asked for by a registration that configures the connection, and never sent through.
        public override HttpMessageHandler PrimaryHandler
        {
            get => _primary ??= new SocketsHttpHandler();
            set => _primary = value;
        }

        public override IList<DelegatingHandler> AdditionalHandlers { get; } = [];

        public override IServiceProvider Services => services;

        public override HttpMessageHandler Build() =>
            throw new NotSupportedException("A call answered in process has no connection to build (ADR-231).");
    }
}
