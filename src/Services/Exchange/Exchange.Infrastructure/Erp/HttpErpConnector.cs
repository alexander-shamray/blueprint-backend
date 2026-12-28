using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Common.Application;
using Common.Domain;
using Exchange.Application.Connector;
using Exchange.Application.Neighbours;
using Exchange.Domain.Flows;
using Exchange.Domain.Sales;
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

    /// <summary>The protocol's reasons for a refusal; one it does not have is read as the last (ADR-367).</summary>
    private static readonly string[] Reasons =
        ["unknown-product", "unknown-location", "unknown-batch", "unknown-document", "out-of-order", "other"];

    private sealed record CapabilitiesBody(bool Products, bool Prices, bool Stock, bool Documents);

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
        long DocumentsThrough,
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

    private sealed record DocumentBody(
        Guid OrderId,
        DateTimeOffset PackedAt,
        string Currency,
        bool? PricesIncludeTax,
        long TotalMinor,
        IReadOnlyList<LineBody> Lines,
        IReadOnlyList<ChargeBody> Charges);

    private sealed record LineBody(
        string ExternalId,
        string Quantity,
        string Unit,
        long UnitPriceMinor,
        long AmountMinor,
        long DiscountMinor,
        string? TaxCategory,
        decimal? TaxRate,
        long? TaxMinor,
        IReadOnlyList<BatchBody> Batches);

    private sealed record BatchBody(string Batch, string Quantity);

    private sealed record ChargeBody(
        string Kind,
        long AmountMinor,
        long DiscountMinor,
        string? TaxCategory,
        decimal? TaxRate,
        long? TaxMinor);

    private sealed record StatusBody(string Status, DateTimeOffset OccurredAt);

    private sealed record RefusalBody(string? Reason, string? Message);

    public async Task<ErpCapabilities> GetCapabilitiesAsync(CancellationToken ct)
    {
        CapabilitiesBody offered = await ReadAsync<CapabilitiesBody>("v1/capabilities", ct) ??
            throw new ConnectorFaultException("The connector answered 410 for its capabilities.");

        return new ErpCapabilities(offered.Products, offered.Prices, offered.Stock, offered.Documents);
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
        string route = $"{Location(code)}/stock{(snapshot ? "/snapshot" : "")}";

        if (await PageAsync<StockPageBody>(route, after, IStockImports.PageSize, ct) is not { } page)
            return null;

        // The location's next number is counted from this one, so one past the protocol's leaves it none (ADR-370).
        return page.AsOf.Kind is DateTimeKind.Unspecified || page.DocumentsThrough is < 0 or > SaleDocument.MaxNumber
            ? throw new ConnectorFaultException("The connector answered a page of stock with no moment or no number.")
            : new ErpStockPage(
                [.. page.Items.Select(item => Record(item, (StockBody s) => Read(s)))],
                page.Next,
                page.More,
                page.ReadId,
                page.DocumentsThrough,
                new DateTimeOffset(page.AsOf).ToUniversalTime());
    }

    public Task<SaleRefusal?> PutDocumentAsync(
        string code,
        long number,
        OrderId order,
        DocumentContent content,
        CancellationToken ct) =>
        PutAsync($"{Location(code)}/documents/{Text(number)}", Body(order, content), ct);

    public Task<SaleRefusal?> PutStatusAsync(
        string code,
        long number,
        SaleStatus status,
        DateTimeOffset occurredAt,
        CancellationToken ct) =>
        PutAsync(
            $"{Location(code)}/documents/{Text(number)}/status",
            new StatusBody(status is SaleStatus.Delivered ? "delivered" : "cancelled", occurredAt),
            ct);

    private static string Location(string code) =>
        PathSegment.Holds(code)
            ? $"v1/locations/{Uri.EscapeDataString(code)}"
            : throw new ConnectorFaultException("The location's code cannot name it in the connector's path.");

    private static string Text(long number) => number.ToString(CultureInfo.InvariantCulture);

    private static string Text(decimal quantity) => quantity.ToString("0.###", CultureInfo.InvariantCulture);

    private static DocumentBody Body(OrderId order, DocumentContent content)
    {
        string currency = content.Currency;

        return new DocumentBody(
            order.Value,
            content.PackedAt,
            currency,
            content.PricesIncludeTax,
            Minor(content.Total, currency),
            [
                .. content.Lines.Select(l => new LineBody(
                    l.ExternalId ?? throw new InvalidOperationException("A document names a product by nothing."),
                    Text(l.Quantity),
                    l.Unit,
                    Minor(l.UnitPrice, currency),
                    Minor(l.Amount, currency),
                    Minor(l.Discount, currency),
                    l.Tax?.Category,
                    l.Tax?.Rate,
                    Minor(l.Tax, currency),
                    [.. l.Batches.Select(b => new BatchBody(b.Code, Text(b.Quantity)))]))
            ],
            [
                .. content.Charges.Select(c => new ChargeBody(
                    c.Kind,
                    Minor(c.Amount, currency),
                    Minor(c.Discount, currency),
                    c.Tax?.Category,
                    c.Tax?.Rate,
                    Minor(c.Tax, currency)))
            ]);
    }

    private static long? Minor(SaleTax? tax, string currency) => tax is null ? null : Minor(tax.Amount, currency);

    private static long Minor(decimal amount, string currency)
    {
        decimal minor = amount;
        for (int place = 0; place < CurrencyMinorUnits.Of(currency); place++)
            minor *= 10m;

        // Cut short, the sale would be posted for less than it was.
        return decimal.IsInteger(minor)
            ? decimal.ToInt64(minor)
            : throw new InvalidOperationException($"An amount in {currency} is not a whole number of minor units.");
    }

    private async Task<SaleRefusal?> PutAsync<T>(string route, T body, CancellationToken ct)
    {
        using HttpResponseMessage response =
            await SendAsync(token => http.PutAsJsonAsync(route, body, Strict, token), ct);

        return response.StatusCode switch
        {
            HttpStatusCode.NoContent => null,
            HttpStatusCode.Conflict => new SaleRefusal(SaleRefusal.NumberTaken, null),
            HttpStatusCode.UnprocessableEntity => await RefusalAsync(response, ct),
            _ => throw new ConnectorFaultException($"The connector answered {(int)response.StatusCode}.")
        };
    }

    // A 422 ends a document whatever it says, so one that says nothing this reads is a refusal still (ADR-367).
    private static async Task<SaleRefusal> RefusalAsync(HttpResponseMessage response, CancellationToken ct)
    {
        RefusalBody? body;
        try
        {
            body = await response.Content.ReadFromJsonAsync<RefusalBody>(Strict, ct);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            body = null;
        }

        return new SaleRefusal(
            body?.Reason is { } reason && Reasons.Contains(reason) ? reason : "other",
            ThirdPartyText.Recordable(body?.Message, SaleRefusal.MaxMessageLength) ? body.Message : null);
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

    // The member the deserialiser would bind: in any case, and the last of several.
    private static string? Text(JsonElement item, string member)
    {
        if (item.ValueKind is not JsonValueKind.Object)
            return null;

        string? text = null;
        foreach (JsonProperty property in item.EnumerateObject())
        {
            if (string.Equals(Readable(() => property.Name), member, StringComparison.OrdinalIgnoreCase))
                text = property.Value.ValueKind is JsonValueKind.String ? Readable(property.Value.GetString) : null;
        }

        return text;

        // Half of a surrogate pair is JSON and is no text, in a member's name as in its value.
        static string? Readable(Func<string?> read)
        {
            try
            {
                return read();
            }
            catch (InvalidOperationException)
            {
                return null;
            }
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
        using HttpResponseMessage response = await SendAsync(token => http.GetAsync(route, token), ct);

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

    private static async Task<HttpResponseMessage> SendAsync(
        Func<CancellationToken, Task<HttpResponseMessage>> sendAsync,
        CancellationToken ct)
    {
        try
        {
            return await sendAsync(ct);
        }
        // ExecutionRejectedException is the pipeline's own refusal: a timeout, an open circuit, the limiter.
        catch (Exception e) when (e is HttpRequestException or ExecutionRejectedException ||
            (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new ConnectorFaultException("The connector did not answer within the budget.", e);
        }
    }
}
