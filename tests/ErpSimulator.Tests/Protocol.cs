using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.OpenApi;
using Microsoft.OpenApi.Reader;
using Shouldly;
using Xunit;

namespace ErpSimulator.Tests;

/// <summary>The protocol's document, and whether a body is one it allows.</summary>
internal static class Protocol
{
    /// <summary>The directory holding <c>Platform.slnx</c>, walked up to from the test's own output.</summary>
    public static string RepositoryRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Platform.slnx")))
                return dir.FullName;
        }

        throw new InvalidOperationException($"No Platform.slnx above {AppContext.BaseDirectory}.");
    }

    public static async Task<OpenApiDocument> DocumentAsync()
    {
        OpenApiReaderSettings settings = new();
        settings.AddYamlReader();

        await using FileStream stream =
            File.OpenRead(Path.Combine(RepositoryRoot(), "docs", "protocols", "erp-exchange-v1.yaml"));
        ReadResult read =
            await OpenApiDocument.LoadAsync(stream, "yaml", settings, TestContext.Current.CancellationToken);
        read.Diagnostic!.Errors.ShouldBeEmpty();

        return read.Document!;
    }

    /// <summary>The schema of one of the document's shared parameters.</summary>
    public static async Task<IOpenApiSchema> ParameterAsync(string name) =>
        (await DocumentAsync()).Components!.Parameters![name].Schema!;

    /// <summary>Holds a body to a schema by the keywords this document uses, and no others.</summary>
    public static void ShouldBeA(this JsonNode? body, IOpenApiSchema schema, string at)
    {
        if (body is null)
        {
            (schema.Type!.Value & JsonSchemaType.Null).ShouldBe(JsonSchemaType.Null, $"{at} is null");
            return;
        }

        if (schema.Enum is { Count: > 0 } words)
            words.Select(word => word!.GetValue<string>()).ShouldContain(body.GetValue<string>(), at);

        switch (body)
        {
            case JsonObject members:
                (schema.Type & JsonSchemaType.Object).ShouldBe(JsonSchemaType.Object, at);
                members.Select(member => member.Key).ShouldBeSubsetOf(schema.Properties!.Keys, at);
                schema.Required!.ShouldBeSubsetOf(members.Select(member => member.Key), at);
                foreach ((string name, JsonNode? value) in members)
                    value.ShouldBeA(schema.Properties[name], $"{at}.{name}");
                break;

            case JsonArray items:
                (schema.Type & JsonSchemaType.Array).ShouldBe(JsonSchemaType.Array, at);
                items.Count.ShouldBeInRange(schema.MinItems ?? 0, schema.MaxItems ?? int.MaxValue, at);
                foreach (JsonNode? item in items)
                    item.ShouldBeA(schema.Items!, $"{at}[]");
                break;

            default:
                ShouldBeAValue(body.AsValue(), schema, at);
                break;
        }
    }

    private static void ShouldBeAValue(JsonValue value, IOpenApiSchema schema, string at)
    {
        switch (value.GetValueKind())
        {
            case JsonValueKind.String:
                string text = value.GetValue<string>();
                if (schema.Type is { } type)
                    (type & JsonSchemaType.String).ShouldBe(JsonSchemaType.String, at);
                text.Length.ShouldBeInRange(schema.MinLength ?? 0, schema.MaxLength ?? int.MaxValue, at);
                if (schema.Pattern is { } pattern)
                    Regex.IsMatch(text, pattern).ShouldBeTrue($"{at} is {text}");
                if (schema.Format == "date-time")
                    text.ShouldMatch(@"T.*(Z|[+-]\d\d:\d\d)$", at);
                if (schema.Format == "uuid")
                    Guid.TryParseExact(text, "D", out _).ShouldBeTrue(at);
                break;

            case JsonValueKind.Number:
                (schema.Type & (JsonSchemaType.Integer | JsonSchemaType.Number)).ShouldNotBe((JsonSchemaType)0, at);
                decimal number = decimal.Parse(value.ToJsonString(), CultureInfo.InvariantCulture);
                if (schema.Minimum is { } minimum)
                    number.ShouldBeGreaterThanOrEqualTo(decimal.Parse(minimum, CultureInfo.InvariantCulture), at);
                if (schema.Maximum is { } maximum)
                    number.ShouldBeLessThanOrEqualTo(decimal.Parse(maximum, CultureInfo.InvariantCulture), at);
                break;

            default:
                (schema.Type & JsonSchemaType.Boolean).ShouldBe(JsonSchemaType.Boolean, at);
                break;
        }
    }
}
