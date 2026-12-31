using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Common.TestSupport;

/// <summary>The OpenAPI document a host's suite recorded, which the release gate compares between versions.</summary>
/// <remarks>The record is <c>tests/&lt;Suite&gt;/openapi.json</c>, so the gate needs no build (ADR-440).</remarks>
public static class OpenApiRecord
{
    public const string FileName = "openapi.json";

    private static readonly JsonSerializerOptions Written = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NewLine = "\r\n",
        WriteIndented = true
    };

    /// <summary>Why the suite's record is not the document served, or null where it is.</summary>
    public static string? Stale(JsonDocument served, Assembly suite)
    {
        ArgumentNullException.ThrowIfNull(suite);

        string record = $"tests/{suite.GetName().Name}/{FileName}";
        string received = Path.Combine(AppContext.BaseDirectory, "openapi.received.json");
        string live = Of(served);
        File.WriteAllText(received, live);

        string file = Path.Combine(ComposeImage.RepositoryRoot(), record);

        return File.Exists(file) && Same(File.ReadAllText(file), live)
            ? null
            : $"{record} is not the document this host serves: replace it from {received} and commit it";
    }

    /// <summary>The document as it is recorded: its members sorted, and what no caller depends on left out.</summary>
    public static string Of(JsonDocument served)
    {
        ArgumentNullException.ThrowIfNull(served);

        JsonObject document = JsonObject.Create(served.RootElement.Clone())!;
        // A server is where this run listened, and an example only illustrates the schema beside it.
        document.Remove("servers");

        foreach (JsonObject operation in
                 from path in document["paths"]!.AsObject()
                 from member in path.Value!.AsObject()
                 select member.Value as JsonObject)
        {
            if (operation?["requestBody"]?["content"] is not JsonObject content)
                continue;

            foreach ((_, JsonNode? media) in content)
                media!.AsObject().Remove("example");
        }

        return Sorted(document)!.ToJsonString(Written) + "\r\n";
    }

    private static bool Same(string recorded, string live) =>
        JsonNode.DeepEquals(JsonNode.Parse(recorded), JsonNode.Parse(live));

    // An array keeps its order, which the generator takes from the declaration.
    private static JsonNode? Sorted(JsonNode? node) =>
        node switch
        {
            JsonObject held => new JsonObject(
                held
                    .OrderBy(member => member.Key, StringComparer.Ordinal)
                    .Select(member => KeyValuePair.Create(member.Key, Sorted(member.Value)))),
            JsonArray held => new JsonArray([.. held.Select(Sorted)]),
            _ => node?.DeepClone()
        };
}
