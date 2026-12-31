using System.Text.Json;
using Common.TestSupport;
using Shouldly;
using Xunit;

namespace Common.Web.Tests;

/// <summary>What <see cref="OpenApiRecord"/> keeps of a served document, and when it calls a record stale.</summary>
public class OpenApiRecordTests
{
    [Fact]
    public void A_record_leaves_out_the_server_and_each_example_and_sorts_the_rest()
    {
        Recorded(
            """
            {
              "servers": [{ "url": "http://localhost" }],
              "paths": {
                "/b": {
                  "post": {
                    "requestBody": { "content": { "application/json": { "schema": {}, "example": { "id": 1 } } } }
                  }
                },
                "/a": { "parameters": [], "get": {} }
              }
            }
            """)
            .ShouldBe(
                """{"paths":{"/a":{"get":{},"parameters":[]},"/b":""" +
                """{"post":{"requestBody":{"content":{"application/json":{"schema":{}}}}}}}}""");
    }

    [Fact]
    public void A_property_named_example_is_the_contracts_and_stays()
    {
        const string Document =
            """{"components":{"schemas":{"Lesson":{"properties":{"example":{"type":"string"}}}}},"paths":{}}""";

        Recorded(Document).ShouldBe(Document);
    }

    [Fact]
    public void A_suite_with_no_record_is_told_which_file_it_owes()
    {
        using JsonDocument served = JsonDocument.Parse("""{"paths":{}}""");

        OpenApiRecord.Stale(served, GetType().Assembly)!.ShouldStartWith("tests/Common.Web.Tests/openapi.json");
    }

    private static string Recorded(string served)
    {
        using JsonDocument document = JsonDocument.Parse(served);
        using JsonDocument recorded = JsonDocument.Parse(OpenApiRecord.Of(document));

        return JsonSerializer.Serialize(recorded.RootElement);
    }
}
