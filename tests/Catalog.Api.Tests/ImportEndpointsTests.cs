using System.Net;
using System.Net.Http.Json;
using Catalog.TestSupport;
using Shouldly;
using Xunit;

namespace Catalog.Api.Tests;

/// <summary>ADR-362's routes over HTTP: whose they are, and the wire shape a sender reads.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ImportEndpointsTests(ServiceFixture fixture) : IAsyncLifetime
{
    private readonly Guid _seller = Guid.CreateVersion7();

    private HttpClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        _client = fixture.Factory.CreateClient();
        await fixture.ResetAsync();
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    private sealed record AnswerBody(
        string ExternalId,
        string Outcome,
        Guid? ProductId,
        int? MinimumRemainingShelfLifeDays,
        string? Reason);

    private sealed record ResultBody(List<AnswerBody> Records);

    private sealed record BoundBody(Guid ProductId, int MinimumRemainingShelfLifeDays);

    /// <summary>As a service that sells nothing, holding <paramref name="permission"/> alone.</summary>
    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        object? body = null,
        string permission = CatalogPermissions.Import)
    {
        using HttpRequestMessage request = new(method, $"/v1/catalog/imports/{path}")
        {
            Content = body is null ? null : JsonContent.Create(body)
        };
        request.Headers.Add(TestAuthHandler.UserHeader, Guid.CreateVersion7().ToString());
        request.Headers.Add(TestAuthHandler.PermissionsHeader, permission);

        return await _client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private async Task<AnswerBody> AnswerAsync(string path, object record)
    {
        HttpResponseMessage response =
            await SendAsync(HttpMethod.Post, path, new { SellerId = _seller, Records = new[] { record } });
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        ResultBody? result =
            await response.Content.ReadFromJsonAsync<ResultBody>(TestContext.Current.CancellationToken);

        return result.ShouldNotBeNull().Records.ShouldHaveSingleItem();
    }

    private static object Lamp(string unit = "C62") => new
    {
        ExternalId = "000/1742",
        AccountingName = "LAMP DESK WALNUT 40W",
        Unit = unit,
        Barcodes = new[] { "4006381333931" },
        ForSale = true,
        Deleted = false
    };

    [Fact]
    public async Task A_product_and_its_price_are_imported_and_the_product_is_found_by_its_identifier()
    {
        AnswerBody created = await AnswerAsync("products", Lamp());
        created.Outcome.ShouldBe("Created");
        created.MinimumRemainingShelfLifeDays.ShouldBe(0);

        AnswerBody priced =
            await AnswerAsync("prices", new { ExternalId = "000/1742", Amount = 54.90m, Currency = "EUR" });
        priced.ShouldBe(created with { Outcome = "Updated" });

        HttpResponseMessage found =
            await SendAsync(HttpMethod.Get, $"products?sellerId={_seller}&externalId=000%2F1742");
        found.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await found.Content.ReadFromJsonAsync<BoundBody>(TestContext.Current.CancellationToken))
            .ShouldBe(new BoundBody(created.ProductId.ShouldNotBeNull(), 0));
    }

    [Fact]
    public async Task A_refused_record_is_a_200_that_names_its_reason()
    {
        AnswerBody refused = await AnswerAsync("products", Lamp(unit: "XXX"));

        refused.ShouldBe(new AnswerBody("000/1742", "Refused", null, null, "product.unit_unlisted"));
    }

    [Fact]
    public async Task An_unknown_identifier_is_a_404_and_a_page_with_no_records_member_a_400()
    {
        (await SendAsync(HttpMethod.Get, $"products?sellerId={_seller}&externalId=nothing"))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await SendAsync(HttpMethod.Post, "products", new { SellerId = _seller }))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await SendAsync(HttpMethod.Post, "prices", new { SellerId = _seller }))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData(CatalogPermissions.Write)]
    [InlineData(CatalogPermissions.Admin)]
    public async Task Neither_a_sellers_permission_nor_an_operators_imports(string permission)
    {
        object body = new { SellerId = _seller, Records = new[] { Lamp() } };

        (await SendAsync(HttpMethod.Post, "products", body, permission))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await SendAsync(HttpMethod.Post, "prices", body, permission))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await SendAsync(HttpMethod.Get, $"products?sellerId={_seller}&externalId=1", permission: permission))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
