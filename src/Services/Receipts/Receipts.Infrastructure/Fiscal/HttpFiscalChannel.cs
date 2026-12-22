using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Common.Application;
using Common.Domain;
using Polly;
using Receipts.Application.Fiscal;
using Receipts.Domain.Documents;
using Receipts.Domain.Orders;

namespace Receipts.Infrastructure.Fiscal;

/// <summary>The one place that knows the receipt protocol's wire format (§3.1, ADR-357).</summary>
internal sealed class HttpFiscalChannel(HttpClient http, FiscalOptions seller, FiscalRoutes routes) : IFiscalChannel
{
    internal const string Route = "v1/receipts";

    private const string KeyHeader = "Idempotency-Key";

    // The document's figures are numbers, and the web defaults would read a quoted one.
    private static readonly JsonSerializerOptions Strict = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.Strict
    };

    private sealed record SellerBody(string Name, string TaxId);

    private sealed record PaymentBody(string Reference, long AmountMinor, string? Channel, string? Means);

    private sealed record LineBody(
        Guid ProductId,
        string? Name,
        decimal Quantity,
        string Unit,
        long UnitPriceMinor,
        long AmountMinor,
        long? DiscountMinor,
        string? TaxCategory,
        decimal? TaxRate,
        long? TaxMinor);

    private sealed record ChargeBody(
        string Kind,
        long AmountMinor,
        long DiscountMinor,
        string? TaxCategory,
        decimal TaxRate,
        long TaxMinor);

    private sealed record ContentBody(
        bool? PricesIncludeTax,
        long? SubtotalMinor,
        long? DiscountMinor,
        long? ChargesMinor,
        long? TaxMinor,
        IReadOnlyList<LineBody> Lines,
        IReadOnlyList<ChargeBody> Charges);

    private sealed record RefundedLineBody(
        Guid ProductId,
        string? Name,
        decimal Quantity,
        string Unit,
        long UnitPriceMinor,
        long AmountMinor,
        string? TaxCategory,
        decimal? TaxRate);

    private sealed record ReceiptBody(
        Guid ReceiptId,
        Guid OrderId,
        string Kind,
        string? SaleReference,
        DateTimeOffset DueAt,
        SellerBody Seller,
        string Currency,
        long AmountMinor,
        IReadOnlyList<PaymentBody> Payments,
        ContentBody? Content,
        IReadOnlyList<RefundedLineBody>? RefundedLines);

    // A DateTime, whose kind tells a time that has an offset from one that this host would read as its own.
    private sealed record IssuedAnswer(
        string? FiscalReference,
        DateTime? IssuedAt,
        string? VerificationUrl,
        string? VerificationCode);

    private sealed record RefusalAnswer(string? Reason);

    public async Task<FiscalAnswer> IssueAsync(FiscalRequest request, CancellationToken ct)
    {
        using HttpRequestMessage message = new(HttpMethod.Post, Route)
        {
            Content = JsonContent.Create(Body(request), options: Strict)
        };
        message.Headers.Add(KeyHeader, request.IdempotencyKey);

        using HttpResponseMessage response = await SendAsync(message, ct);

        return response.StatusCode switch
        {
            HttpStatusCode.Created => Read(await ReadAsync<IssuedAnswer>(response, ct)),
            HttpStatusCode.UnprocessableEntity => Read(await ReadAsync<RefusalAnswer>(response, ct)),
            _ => throw new FiscalChannelUnavailableException(
                $"The fiscal channel answered {(int)response.StatusCode}.")
        };
    }

    private static FiscalAnswer.Issued Read(IssuedAnswer? answer) =>
        answer is { FiscalReference: { } reference, IssuedAt: { Kind: not DateTimeKind.Unspecified } issuedAt } &&
        ThirdPartyText.Recordable(reference, ReceiptLimits.MaxFiscalReferenceLength) &&
        (answer.VerificationUrl is null || IsLink(answer.VerificationUrl)) &&
        (answer.VerificationCode is null ||
            ThirdPartyText.Recordable(answer.VerificationCode, ReceiptLimits.MaxVerificationLength))
            ? new FiscalAnswer.Issued(
                new FiscalRecord(
                    reference,
                    new DateTimeOffset(issuedAt).ToUniversalTime(),
                    answer.VerificationUrl,
                    answer.VerificationCode))
            : throw new FiscalChannelUnavailableException("The fiscal channel answered 201 with no receipt in it.");

    private static FiscalAnswer.Refused Read(RefusalAnswer? answer) =>
        answer is { Reason: { } reason } && OpenCode.Is(reason)
            ? new FiscalAnswer.Refused(reason)
            : throw new FiscalChannelUnavailableException("The fiscal channel answered 422 with no reason in it.");

    // Shown to the customer, so it is https and carries no credential.
    private static bool IsLink(string url) =>
        ThirdPartyText.Recordable(url, ReceiptLimits.MaxVerificationLength) &&
        Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed) &&
        parsed.Scheme == Uri.UriSchemeHttps &&
        parsed.UserInfo.Length == 0;

    private ReceiptBody Body(FiscalRequest request)
    {
        Receipt receipt = request.Receipt;
        string currency = receipt.Currency;

        return new ReceiptBody(
            receipt.Id.Value,
            receipt.Order.Value,
            receipt.Kind is ReceiptKind.Sale ? "sale" : "refund",
            request.SaleReference,
            receipt.DueAt,
            new SellerBody(seller.SellerName, seller.SellerTaxId),
            currency,
            Minor(receipt.Amount, currency),
            [
                .. receipt.Payments.Select(p => new PaymentBody(
                    p.Reference,
                    Minor(p.Amount, currency),
                    p.Channel,
                    routes.MeansOf(p.Channel)))
            ],
            request.Content is { } content ? Body(content) : null,
            request.Returned.Count == 0 ? null : [.. request.Returned.Select(r => Body(r, currency))]);
    }

    private static RefundedLineBody Body(ReturnedLine returned, string currency) =>
        new(
            returned.Line.ProductId,
            returned.Line.ProductName,
            returned.Quantity,
            returned.Line.Unit,
            Minor(returned.Line.UnitPrice, currency),
            Minor(returned.Amount, currency),
            returned.Line.TaxCategory,
            returned.Line.TaxRate);

    private static ContentBody Body(PackedContent content)
    {
        string currency = content.Currency;

        return new ContentBody(
            content.PricesIncludeTax,
            Minor(content.Subtotal, currency),
            Minor(content.DiscountTotal, currency),
            Minor(content.ChargesTotal, currency),
            Minor(content.TaxTotal, currency),
            [
                .. content.Lines.Select(l => new LineBody(
                    l.ProductId,
                    l.ProductName,
                    l.Quantity,
                    l.Unit,
                    Minor(l.UnitPrice, currency),
                    Minor(LineAmount.Of(l.UnitPrice, l.Quantity, currency), currency),
                    Minor(l.DiscountAmount, currency),
                    l.TaxCategory,
                    l.TaxRate,
                    Minor(l.TaxAmount, currency)))
            ],
            [
                .. content.Charges.Select(c => new ChargeBody(
                    c.Kind,
                    Minor(c.Amount, currency),
                    Minor(c.DiscountAmount, currency),
                    c.TaxCategory,
                    c.TaxRate,
                    Minor(c.TaxAmount, currency)))
            ]);
    }

    private static long? Minor(decimal? amount, string currency) =>
        amount is { } stated ? Minor(stated, currency) : null;

    private static long Minor(decimal amount, string currency)
    {
        decimal minor = amount;
        for (int place = 0; place < CurrencyMinorUnits.Of(currency); place++)
            minor *= 10m;

        // Cut short, the receipt would state less than was paid.
        return decimal.IsInteger(minor)
            ? decimal.ToInt64(minor)
            : throw new InvalidOperationException($"An amount in {currency} is not a whole number of minor units.");
    }

    private static async Task<T?> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(Strict, ct);
        }
        // An undecodable charset surfaces as InvalidOperationException before the parser runs.
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            throw new FiscalChannelUnavailableException(
                $"The fiscal channel answered {(int)response.StatusCode} with no JSON this reads.",
                e);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken ct)
    {
        try
        {
            return await http.SendAsync(message, ct);
        }
        // ExecutionRejectedException is the pipeline's own refusal: a timeout, an open circuit, the limiter.
        catch (Exception e) when (e is HttpRequestException or ExecutionRejectedException ||
            (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new FiscalChannelUnavailableException("The fiscal channel did not answer within the budget.", e);
        }
    }
}
