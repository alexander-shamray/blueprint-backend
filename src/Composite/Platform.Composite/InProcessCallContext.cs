using Grpc.Core;

namespace Platform.Composite;

/// <summary>The call context ADR-227's owner is invoked with, in place of the one a request would give it.</summary>
internal sealed class InProcessCallContext : ServerCallContext
{
    /// <summary>The entry <c>ServerCallContextExtensions.GetHttpContext</c> reads from a context not its own.</summary>
    internal const string HttpContextKey = "__HttpContext";

    private readonly InProcessCall _call;
    private readonly Dictionary<object, object> _state;
    private readonly string _method;
    private readonly string _host;
    private readonly string _peer;
    private readonly Metadata _requestHeaders;
    private readonly Metadata _responseTrailers = [];
    private readonly AuthContext _auth = new(null, []);

    public InProcessCallContext(
        InProcessCall call,
        HttpContext http,
        string method,
        string host,
        string peer,
        Metadata requestHeaders)
    {
        _call = call;
        _state = new Dictionary<object, object> { [HttpContextKey] = http };
        _method = method;
        _host = host;
        _peer = peer;
        _requestHeaders = requestHeaders;
    }

    protected override string MethodCore => _method;

    protected override string HostCore => _host;

    protected override string PeerCore => _peer;

    protected override DateTime DeadlineCore => _call.Deadline;

    protected override Metadata RequestHeadersCore => _requestHeaders;

    protected override CancellationToken CancellationTokenCore => _call.Cancellation;

    protected override Metadata ResponseTrailersCore => _responseTrailers;

    protected override Status StatusCore { get; set; }

    protected override WriteOptions? WriteOptionsCore { get; set; }

    protected override AuthContext AuthContextCore => _auth;

    protected override IDictionary<object, object> UserStateCore => _state;

    protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options) =>
        throw new NotSupportedException("A call answered in process propagates no context (ADR-227).");

    protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders)
    {
        ArgumentNullException.ThrowIfNull(responseHeaders);

        return _call.TrySendHeaders(responseHeaders)
            ? Task.CompletedTask
            : throw new InvalidOperationException("Response headers can only be sent once per call.");
    }
}
