using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using Microsoft.OpenApi;
using Microsoft.OpenApi.Reader;
using Notifications.Application.Contacts;
using Notifications.Infrastructure.Delivery;
using Notifications.Infrastructure.Sms;
using Shouldly;
using Xunit;

namespace Notifications.Worker.Tests;

/// <summary>The SMS protocol's document names what the adapter sends and reads, and nothing else.</summary>
/// <remarks>ADR-270: a document nothing reads is the one that falls behind the adapter.</remarks>
public sealed class SmsProtocolDocumentTests
{
    [Fact]
    public async Task The_document_is_one_put_and_one_get_with_the_adapter_s_answers_and_its_body()
    {
        OpenApiDocument document = await DocumentAsync();

        (string path, IOpenApiPathItem item) = document.Paths.ShouldHaveSingleItem();
        path.ShouldBe("/v1/messages/{id}");
        item.Operations!.Keys.ShouldBe([HttpMethod.Put, HttpMethod.Get], ignoreOrder: true);
        OpenApiOperation put = item.Operations[HttpMethod.Put];
        put.Responses!.Keys.ShouldBe(["202", "401", "403", "422", "429", "503"], ignoreOrder: true);

        IOpenApiSchema body = put.RequestBody!.Content!["application/json"].Schema!;
        string[] sent = [.. Members("SendBody")];
        body.Properties!.Keys.ShouldBe(sent, ignoreOrder: true);
        body.Required!.ShouldBe(sent, ignoreOrder: true);

        Status(put, "202").ShouldBe("accepted");
        Status(put, "422").ShouldBe("refused");

        OpenApiOperation get = item.Operations[HttpMethod.Get];
        get.RequestBody.ShouldBeNull();
        get.Responses!.Keys.ShouldBe(["200", "401", "403", "404", "405", "429", "503"], ignoreOrder: true);
        IOpenApiSchema status = get.Responses["200"].Content!["application/json"].Schema!;
        status.Properties!.Keys.ShouldBe(Members("SendAnswer"), ignoreOrder: true);
        status.Properties["status"].AnyOf![0].Enum!.Select(word => word!.GetValue<string>())
            .ShouldBe(["accepted", "delivered", "failed"], ignoreOrder: true, "the words ReadAsync names (ADR-294)");
    }

    [Fact]
    public async Task The_caller_s_figures_are_the_ones_the_reads_run_on()
    {
        Dictionary<string, string> held = new()
        {
            ["pollInterval"] = XmlConvert.ToString(SmsReceiptWorker.PollInterval),
            ["readsAtOnce"] = new SendPacingOptions().ReceiptClaimBatchSize.ToString(CultureInfo.InvariantCulture),
            ["readAfterExpiry"] = XmlConvert.ToString(SmsReceiptWorker.ReadAfterExpiry)
        };

        JsonObject caller = ((await DocumentAsync()).Extensions!["x-caller"] as JsonNodeExtension)!.Node.AsObject();

        caller.ToDictionary(member => member.Key, member => member.Value!.ToString()).ShouldBe(held, ignoreOrder: true);
    }

    [Theory]
    [InlineData("+9990000")]
    [InlineData("+999000000000000")]
    [InlineData("+999000")]
    [InlineData("+9990000000000000")]
    [InlineData("+07010000000")]
    public async Task The_document_s_number_is_the_one_the_contact_read_keeps(string number)
    {
        OpenApiDocument document = await DocumentAsync();
        string pattern = document.Components!.Schemas!["Message"].Properties!["to"].Pattern!;

        System.Text.RegularExpressions.Regex.IsMatch(number, pattern).ShouldBe(PhoneNumber.IsOne(number));
    }

    private static string Status(OpenApiOperation operation, string code)
    {
        IOpenApiSchema answer = operation.Responses![code].Content!["application/json"].Schema!;
        answer.Properties!.Keys.ShouldBe(Members("SendAnswer"), ignoreOrder: true);

        return answer.Properties["status"].Const!;
    }

    private static IEnumerable<string> Members(string record) =>
        typeof(HttpSmsChannel)
            .GetNestedType(record, BindingFlags.NonPublic)!
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name));

    private static async Task<OpenApiDocument> DocumentAsync()
    {
        string path = Path.Combine(RepositoryRoot.Locate(), "docs", "protocols", "sms-provider-v1.yaml");
        OpenApiReaderSettings settings = new();
        settings.AddYamlReader();

        await using FileStream stream = File.OpenRead(path);
        ReadResult read =
            await OpenApiDocument.LoadAsync(stream, "yaml", settings, TestContext.Current.CancellationToken);
        read.Diagnostic!.Errors.ShouldBeEmpty();

        return read.Document!;
    }
}
