using System.Reflection;
using System.Text.Json;
using Microsoft.OpenApi;
using Microsoft.OpenApi.Reader;
using Notifications.Application.Contacts;
using Notifications.Infrastructure.Sms;
using Shouldly;
using Xunit;

namespace Notifications.Worker.Tests;

/// <summary>The SMS protocol's document names what the adapter sends and reads, and nothing else.</summary>
/// <remarks>ADR-270: a document nothing reads is the one that falls behind the adapter.</remarks>
public sealed class SmsProtocolDocumentTests
{
    [Fact]
    public async Task The_document_is_one_put_with_the_adapter_s_answers_and_its_body()
    {
        OpenApiDocument document = await DocumentAsync();

        (string path, IOpenApiPathItem item) = document.Paths.ShouldHaveSingleItem();
        path.ShouldBe("/v1/messages/{id}");
        (HttpMethod method, OpenApiOperation put) = item.Operations!.ShouldHaveSingleItem();
        method.ShouldBe(HttpMethod.Put);
        put.Responses!.Keys.ShouldBe(["202", "401", "403", "422", "429", "503"], ignoreOrder: true);

        IOpenApiSchema body = put.RequestBody!.Content!["application/json"].Schema!;
        string[] sent = [.. Members("SendBody")];
        body.Properties!.Keys.ShouldBe(sent, ignoreOrder: true);
        body.Required!.ShouldBe(sent, ignoreOrder: true);

        Status(put, "202").ShouldBe("accepted");
        Status(put, "422").ShouldBe("refused");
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
