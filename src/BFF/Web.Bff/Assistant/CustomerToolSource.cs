using System.Text.Json.Nodes;
using Common.Assistant.Tools;
using Grpc.Core;
using static Web.Bff.Assistant.ToolAnswer;

namespace Web.Bff.Assistant;

/// <summary>A source of the assistant's read tools, scoped to the caller the core passes (ADR-151).</summary>
/// <remarks>
/// What one service answers can be a source of its own, which goes with it (ADR-454). A refusal is a result, never an
/// exception.
/// </remarks>
public abstract partial class CustomerToolSource(ILogger log) : IToolSource
{
    protected const string ProductId = "The product's id, as search_products or an order line carries it.";

    protected static readonly ToolAnnotations Reads = new(
        ReadOnlyHint: true,
        DestructiveHint: false,
        IdempotentHint: true,
        OpenWorldHint: false);

    public abstract IReadOnlyList<ToolDescriptor> Tools { get; }

    /// <summary>What the model is told of these tools after <see cref="AssistantRuntime.Instructions"/>, or nothing.
    /// </summary>
    public virtual string Guidance => "";

    public async ValueTask<ToolOutcome> InvokeAsync(
        string name,
        JsonObject input,
        ToolContext context,
        CancellationToken cancellationToken)
    {
        // The core's caller is this host's subject, so a tool never reads another customer's rows (§10.7).
        if (!Guid.TryParse(context.Caller.Id, out Guid customer))
            return Refused("no_customer");

        try
        {
            return await AnswerAsync(name, input, customer, cancellationToken);
        }
        catch (RpcException e) when (e.StatusCode == StatusCode.Cancelled &&
                                     cancellationToken.IsCancellationRequested)
        {
            // gRPC reports a cancelled call as an RpcException, so the core's timeout and cancel branches see it as
            // the cancellation it is, not as a hop that is down.
            throw new OperationCanceledException(e.Message, e, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            ToolFailed(log, name, Fault(e));

            // A code, not the message the core would pass on: a database's text is no customer's to send (ADR-151).
            return Refused(Unavailable(name, e));
        }
    }

    protected abstract Task<ToolOutcome> AnswerAsync(
        string name,
        JsonObject input,
        Guid customer,
        CancellationToken cancellationToken);

    /// <summary>The code of the refusal a tool answers after a failure.</summary>
    protected abstract string Unavailable(string name, Exception failure);

    protected static JsonObject Schema(JsonObject properties, params string[] required) =>
        new()
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = new JsonArray([.. required.Select(r => (JsonNode)r)]),
            ["additionalProperties"] = false
        };

    protected static JsonObject Currency() =>
        new()
        {
            ["type"] = "string",
            ["pattern"] = "^[A-Za-z]{3}$",
            ["description"] = "An ISO 4217 code, such as the currency of the customer's orders."
        };

    protected static JsonObject Uuid(string description) =>
        new() { ["type"] = "string", ["format"] = "uuid", ["description"] = description };

    // The status too, since every hop's failure is the one type.
    private static string Fault(Exception e) =>
        e is RpcException rpc ? $"{nameof(RpcException)} ({rpc.StatusCode})" : e.GetType().Name;

    // CA1848 (ADR-019). The type and not the exception: its message can carry the customer's data (§13.4).
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Warning,
        Message = "The assistant's tool {Tool} answered a refusal after a {Fault}.")]
    private static partial void ToolFailed(ILogger logger, string tool, string fault);
}
