using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Common.Assistant.Tools;

namespace Web.Bff.Assistant;

/// <summary>How this host's tools read what the model sent and write what it reads back (ADR-151).</summary>
internal static class ToolAnswer
{
    // The redactor reads the serialised text, and the default encoder writes a telephone number's + as \u002B.
    private static readonly JsonSerializerOptions Json =
        new(JsonSerializerOptions.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static ToolOutcome Found(object value) => new(true, JsonSerializer.Serialize(value, Json));

    /// <summary>A result the model reads and the client is shown as well (ADR-351).</summary>
    public static ToolOutcome Shown(object value) =>
        Found(value) with { Shown = JsonSerializer.SerializeToNode(value, Json)!.AsObject() };

    public static ToolOutcome Refused(string code) =>
        new(false, JsonSerializer.Serialize(new { Error = code }, Json));

    /// <summary>A refusal that names the products it is about, so the model asks again without them.</summary>
    public static ToolOutcome Refused(string code, params Guid[] products) =>
        new(false, JsonSerializer.Serialize(new { Error = code, Products = products }, Json));

    public static bool TryGuid(JsonObject input, string key, out Guid value)
    {
        value = Guid.Empty;

        return TryText(input, key, out string text) && Guid.TryParse(text, out value);
    }

    /// <summary>The input's <c>currency</c>, upper-cased as Catalog stores it.</summary>
    public static bool TryCurrency(JsonObject input, out string currency)
    {
        bool read = TryText(input, "currency", out string text) && text.Length == 3 && text.All(char.IsAsciiLetter);
        currency = read ? text.ToUpperInvariant() : "";

        return read;
    }

    public static bool TryText(JsonObject input, string key, out string text)
    {
        text = input[key] is JsonValue node && node.TryGetValue(out string? value) ? value : "";

        return text.Length > 0;
    }
}
