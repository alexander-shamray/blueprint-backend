using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Common.Application;
using Exchange.Application.Connector;
using Exchange.Application.Neighbours;
using Exchange.Domain.Flows;
using Polly;

namespace Exchange.Infrastructure.Erp;

/// <summary>The one place that knows the ERP exchange protocol's wire format (§3.1, ADR-367).</summary>
internal sealed partial class HttpErpConnector(HttpClient http) : IErpConnector
{
    // The document's figures are numbers, and the web defaults would read a quoted one.
    private static readonly JsonSerializerOptions Strict = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.Strict,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    private sealed record CapabilitiesBody(bool Products, bool Prices, bool Stock);

    private interface IPageBody
    {
        IReadOnlyList<JsonElement> Items { get; }

        string Next { get; }
    }

    private sealed record PageBody(IReadOnlyList<JsonElement> Items, string Next, bool More) : IPageBody;

    // A DateTime, whose kind tells a time that has an offset from one that this host would read as its own.
    private sealed record StockPageBody(
        IReadOnlyList<JsonElement> Items,
        string Next,
        bool More,
        Guid ReadId,
        DateTime AsOf) : IPageBody;

    private sealed record ProductBody(
        string ExternalId,
        string? AccountingName,
        string? Unit,
        IReadOnlyList<string>? Barcodes,
        bool? ForSale,
        bool Deleted);

    private sealed record PriceBody(string ExternalId, long AmountMinor, string Currency);

    // A string, so that what has an offset is told from what this host would read as its own time.
    private sealed record StockBody(string ExternalId, string Batch, string Quantity, string? Expiry);

    public async Task<ErpCapabilities> GetCapabilitiesAsync(CancellationToken ct)
    {
        CapabilitiesBody offered = await ReadAsync<CapabilitiesBody>("v1/capabilities", ct) ??
            throw new ConnectorFaultException("The connector answered 410 for its capabilities.");

        return new ErpCapabilities(offered.Products, offered.Prices, offered.Stock);
    }

    public async Task<ErpPage<ErpProduct>?> ReadProductsAsync(string? after, CancellationToken ct) =>
        Page(
            await PageAsync<PageBody>("v1/products", after, ICatalogImports.PageSize, ct),
            (ProductBody p) =>
                p.Deleted || p is { AccountingName: not null, Unit: not null, Barcodes: not null, ForSale: not null }
                    ? new ErpProduct(p.ExternalId, p.AccountingName, p.Unit, p.Barcodes, p.ForSale, p.Deleted)
                    : null);

    public async Task<ErpPage<ErpPrice>?> ReadPricesAsync(string? after, CancellationToken ct) =>
        Page(
            await PageAsync<PageBody>("v1/prices", after, ICatalogImports.PageSize, ct),
            (PriceBody p) => new ErpPrice(p.ExternalId, p.AmountMinor, p.Currency));

    public async Task<ErpStockPage?> ReadStockAsync(
        string code,
        string? after,
        bool snapshot,
        CancellationToken ct)
    {
        if (!PathSegment.Holds(code))
            throw new ConnectorFaultException("The location's code cannot name it in the connector's path.");

        string route = $"v1/locations/{Uri.EscapeDataString(code)}/stock{(snapshot ? "/snapshot" : "")}";

        if (await PageAsync<StockPageBody>(route, after, IStockImports.PageSize, ct) is not { } page)
            return null;

        return page.AsOf.Kind is DateTimeKind.Unspecified
            ? throw new ConnectorFaultException("The connector answered a page of stock whose asOf has no offset.")
            : new ErpStockPage(
                [.. page.Items.Select(item => Record(item, (StockBody s) => Read(s)))],
                page.Next,
                page.More,
                page.ReadId,
                new DateTimeOffset(page.AsOf).ToUniversalTime());
    }

    private static ErpPage<TRecord>? Page<TBody, TRecord>(PageBody? page, Func<TBody, TRecord?> read)
        where TBody : class
        where TRecord : class =>
        page is null ? null : new ErpPage<TRecord>([.. page.Items.Select(i => Record(i, read))], page.Next, page.More);

    // Each read by itself, so that one the protocol does not have is refused alone and its page goes on.
    private static ErpRecord<TRecord> Record<TBody, TRecord>(JsonElement item, Func<TBody, TRecord?> read)
        where TBody : class
        where TRecord : class
    {
        string? externalId = Text(item, "externalId");
        string? batch = Text(item, "batch");

        try
        {
            TRecord? record = item.Deserialize<TBody>(Strict) is { } body ? read(body) : null;

            return new ErpRecord<TRecord>(externalId, record, batch);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return new ErpRecord<TRecord>(externalId, null, batch);
        }
    }

    private static string? Text(JsonElement item, string member)
    {
        try
        {
            return item.ValueKind is JsonValueKind.Object &&
                item.TryGetProperty(member, out JsonElement value) &&
                value.ValueKind is JsonValueKind.String
                    ? value.GetString()
                    : null;
        }
        // Half of a surrogate pair is JSON and is no text, in a member's name as in its value.
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static ErpStock? Read(StockBody body)
    {
        if (!QuantityForm().IsMatch(body.Quantity) ||
            !decimal.TryParse(
                body.Quantity,
                NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out decimal quantity))
        {
            return null;
        }

        if (body.Expiry is null)
            return new ErpStock(body.ExternalId, body.Batch, quantity, null);

        return DateTime.TryParse(
                body.Expiry,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out DateTime expiry) &&
            expiry.Kind is not DateTimeKind.Unspecified
                ? new ErpStock(body.ExternalId, body.Batch, quantity, new DateTimeOffset(expiry).ToUniversalTime())
                : null;
    }

    // The document's own form of a quantity.
    [GeneratedRegex(@"\A(0|[1-9][0-9]*)(\.[0-9]{1,3})?\z")]
    private static partial Regex QuantityForm();

    private async Task<T?> PageAsync<T>(string route, string? after, int limit, CancellationToken ct)
        where T : class, IPageBody
    {
        string cursor = after is null ? "" : $"&after={Uri.EscapeDataString(after)}";
        T? page = await ReadAsync<T>($"{route}?limit={limit}{cursor}", ct);

        // A longer page than was asked for would be refused by the owner whole, and a longer cursor by this table.
        return page is null || (page.Items.Count <= limit && page.Next.Length is > 0 and <= ImportFlow.MaxCursorLength)
            ? page
            : throw new ConnectorFaultException("The connector answered a page over the protocol's limits.");
    }

    /// <summary>The answer, or null where the connector no longer holds what the request names.</summary>
    private async Task<T?> ReadAsync<T>(string route, CancellationToken ct)
        where T : class
    {
        using HttpResponseMessage response = await SendAsync(route, ct);

        return response.StatusCode switch
        {
            HttpStatusCode.OK => await BodyAsync<T>(response, ct),
            HttpStatusCode.Gone => null,
            _ => throw new ConnectorFaultException($"The connector answered {(int)response.StatusCode}.")
        };
    }

    private static async Task<T> BodyAsync<T>(HttpResponseMessage response, CancellationToken ct)
        where T : class
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(Strict, ct) ??
                throw new ConnectorFaultException("The connector answered 200 with nothing in it.");
        }
        // An undecodable charset surfaces as InvalidOperationException before the parser runs.
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            throw new ConnectorFaultException("The connector answered 200 with no JSON this reads.", e);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(string route, CancellationToken ct)
    {
        try
        {
            return await http.GetAsync(route, ct);
        }
        // ExecutionRejectedException is the pipeline's own refusal: a timeout, an open circuit, the limiter.
        catch (Exception e) when (e is HttpRequestException or ExecutionRejectedException ||
            (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new ConnectorFaultException("The connector did not answer within the budget.", e);
        }
    }
}
