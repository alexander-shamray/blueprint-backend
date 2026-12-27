using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Common.Assistant.Providers;

/// <summary>
/// One message of a conversation's history (AI assistant design §7). The history is append-only: nothing earlier is
/// edited, reordered or trimmed, and an assistant message's opaque blocks go back to the adapter exactly as it gave
/// them.
/// </summary>
public abstract record HistoryMessage;

/// <summary>
/// The caller's message as the provider is sent it: redacted, with the turn's context and the language rule.
/// </summary>
public sealed record UserMessage(string Content) : HistoryMessage;

/// <summary>
/// A JPEG and the words about it, for a host's own round. <see cref="AssistantSession"/> never makes one, so no
/// conversation's history holds a photo, and an adapter keeps it out of the provider's prompt cache (ADR-369).
/// </summary>
public sealed record PhotoMessage(ReadOnlyMemory<byte> Jpeg, string Content) : HistoryMessage;

/// <summary>
/// One provider round's reply as the blocks it came in, whose order an adapter keeps, each run of text as one
/// <see cref="TextDelta"/>. <see cref="Text"/>, <see cref="Calls"/> and <see cref="Opaque"/> are views of it.
/// </summary>
// The views are what is serialised: a block's declared type is abstract, and would be written, and counted, empty.
public sealed record AssistantMessage([property: JsonIgnore] IReadOnlyList<ProviderEvent> Blocks) : HistoryMessage
{
    public string Text => string.Concat(Blocks.OfType<TextDelta>().Select(t => t.Text));

    public IReadOnlyList<ToolCall> Calls => [.. Blocks.OfType<ToolCall>()];

    public IReadOnlyList<JsonNode> Opaque => [.. Blocks.OfType<Opaque>().Select(o => o.Payload)];
}

/// <summary>Every result of one tool round, in one message, in the order the calls were asked for.</summary>
public sealed record ToolResultsMessage(IReadOnlyList<ToolResult> Results) : HistoryMessage;

/// <summary>A tool call's result, redacted and cut to the size bound.</summary>
public sealed record ToolResult(string CallId, bool Ok, string Content);
