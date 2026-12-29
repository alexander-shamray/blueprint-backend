using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Common.Application;
using Common.Domain;
using Microsoft.Extensions.Logging;
using Ordering.Application;
using Ordering.Application.Orders;
using Ordering.Application.Orders.Pricing;
using Ordering.Domain.Common;
using Ordering.Domain.Orders;
using Polly;

namespace Ordering.Infrastructure.Pricing;

/// <summary>The one place that knows the pricing protocol's wire format (§3.1, ADR-347).</summary>
/// <remarks>What it cannot read or could not place is a fault and never a guess (ADR-347), so an order costs what the
/// service said or is not placed.</remarks>
internal sealed class HttpPricingStep(
    IHttpClientFactory clients,
    IReservationLedger ledger,
    PricingMetrics metrics,
    TimeProvider clock,
    ILogger<HttpPricingStep> logger) : IPricingStep
{
    /// <summary>The reason that says what <c>order.code_unknown</c> says, whoever prices the order.</summary>
    internal const string UnknownReason = "unknown";

    // CA1848 (ADR-019). The fault is named by type alone, since its message may quote what the service sent (ADR-084).
    private static readonly Action<ILogger, string, string, Exception?> Unanswered =
        LoggerMessage.Define<string, string>(
            LogLevel.Warning,
            new EventId(1, nameof(Unanswered)),
            "The pricing service priced nothing: {Why} ({Fault}).");

    // The document's amounts are numbers, and the web defaults would read a quoted one.
    private static readonly JsonSerializerOptions Strict = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.Strict
    };

    private sealed record LineBody(Guid ProductId, decimal Quantity, string Unit, long AmountMinor);

    private sealed record DestinationBody(
        string PostalCode,
        string City,
        string Country,
        decimal? Latitude,
        decimal? Longitude);

    private sealed record QuoteBody(
        Guid? CustomerId,
        string Currency,
        long SubtotalMinor,
        IReadOnlyList<LineBody> Lines,
        DestinationBody Destination,
        IReadOnlyList<string> Codes);

    private sealed record ChargeAnswer(string? Kind, long? AmountMinor, string? TaxCategory);

    private sealed record DiscountAnswer(string? Kind, long? AmountMinor, Guid? ProductId, string? Charge);

    private sealed record QuoteAnswer(
        IReadOnlyList<ChargeAnswer?>? Charges,
        IReadOnlyList<DiscountAnswer?>? Discounts);

    private sealed record RefusalAnswer(string? Code, string? Reason);

    private sealed class NotPricedException(string why, Exception? inner = null) : Exception(why, inner);

    /// <summary>Where one order's reservation is, from the configured address.</summary>
    internal static string ReservationPath(Guid order) => $"v1/reservations/{order}";

    public Task<Result<PricingAnswer>> QuoteAsync(PricingRequest request, CancellationToken ct) =>
        PriceAsync(request, reserveFor: null, ct);

    public Task<Result<PricingAnswer>> ReserveAsync(OrderId order, PricingRequest request, CancellationToken ct) =>
        PriceAsync(request, order, ct);

    public Task<bool> KeepAsync(OrderId order, CancellationToken ct) => ledger.KeepAsync(order, ct);

    public Task GiveBackAsync(OrderId order) => ledger.GiveBackAsync(order);

    private async Task<Result<PricingAnswer>> PriceAsync(
        PricingRequest request,
        OrderId? reserveFor,
        CancellationToken ct)
    {
        if (request.Destination is not { } destination)
            return Result.Failure<PricingAnswer>(OrderErrors.DestinationNeeded);

        // Every line is at most the subtotal, so this bounds them all.
        if (request.Subtotal.Amount >= OrderAmounts.Ceiling || !TryMinor(request.Subtotal, out long subtotal))
            return Result.Failure<PricingAnswer>(OrderErrors.TotalBeyondCeiling);

        // Before the service is asked, so that whatever becomes of this request the worker ends what it held.
        if (reserveFor is { } order)
            await ledger.OpenAsync(order, ct);

        long started = clock.GetTimestamp();
        try
        {
            Result<PricingAnswer> answer = await AskAsync(request, reserveFor, destination, subtotal, ct);
            metrics.Answered(
                answer.IsFailure ? PricingMetrics.Refused
                : reserveFor is null ? PricingMetrics.Quoted
                : PricingMetrics.Reserved,
                clock.GetElapsedTime(started));
            return answer;
        }
        catch (NotPricedException e)
        {
            metrics.Answered(PricingMetrics.Unavailable, clock.GetElapsedTime(started));
            Unanswered(logger, e.Message, e.InnerException?.GetType().Name ?? "no exception", null);
            return Result.Failure<PricingAnswer>(OrderErrors.PricingUnavailable);
        }
    }

    private async Task<Result<PricingAnswer>> AskAsync(
        PricingRequest request,
        OrderId? reserveFor,
        PricingDestination destination,
        long subtotal,
        CancellationToken ct)
    {
        // The one body for both, so an order is priced from what its quote was.
        using HttpRequestMessage message = new(
            reserveFor is null ? HttpMethod.Post : HttpMethod.Put,
            reserveFor is { } order ? ReservationPath(order.Value) : "v1/quotes")
        {
            Content = JsonContent.Create(
                new QuoteBody(
                    request.Customer?.Value,
                    request.Subtotal.Currency,
                    subtotal,
                    [.. request.Lines.Select(l => new LineBody(l.Product.Value, l.Quantity, l.Unit, Minor(l.Amount)))],
                    new DestinationBody(
                        destination.PostalCode,
                        destination.City,
                        destination.Country,
                        destination.Latitude,
                        destination.Longitude),
                    request.Codes))
        };

        // An order's reservation never shares a circuit with what an anonymous caller can make fail (ADR-429).
        HttpClient http = clients.CreateClient(
            reserveFor is null && request.Customer is null
                ? ExternalPricingHop.VisitorClientName
                : ExternalPricingHop.ClientName);
        using HttpResponseMessage response = await SendAsync(http, message, ct);

        return response.StatusCode switch
        {
            HttpStatusCode.OK => Result.Success(Read(request, await ReadAsync<QuoteAnswer>(response, ct))),
            HttpStatusCode.UnprocessableEntity => Result.Failure<PricingAnswer>(
                Read(request, await ReadAsync<RefusalAnswer>(response, ct))),
            _ => throw new NotPricedException($"it answered {(int)response.StatusCode}")
        };
    }

    private static Error Read(PricingRequest request, RefusalAnswer? refusal)
    {
        // A code the customer typed, since the refusal is shown to them and quotes it.
        if (refusal is not { Code: { } code, Reason: { } reason }
            || !request.Codes.Contains(code, StringComparer.Ordinal)
            || !OpenCode.Is(reason))
        {
            throw new NotPricedException("it answered 422 with a body that refuses no code of this order");
        }

        return reason == UnknownReason ? OrderErrors.CodeUnknown(code) : OrderErrors.CodeRefused(code, reason);
    }

    private static PricingAnswer Read(PricingRequest request, QuoteAnswer? answer)
    {
        if (answer is not { Charges: { } charged, Discounts: { } discounted })
            throw new NotPricedException("it answered 200 with a body that is not a quote");
        if (charged.Count > ExternalPricingHop.MaxCharges || discounted.Count > ExternalPricingHop.MaxDiscounts)
            throw new NotPricedException("it answered with more charges or discounts than an order takes");

        string currency = request.Subtotal.Currency;
        PricedCharge[] charges = [.. charged.Select(c => Charge(c, currency))];
        if (charges.DistinctBy(c => c.Kind).Count() != charges.Length)
            throw new NotPricedException("it answered with two charges of one kind");

        DiscountItem[] discounts = [.. discounted.Select(d => Discount(d, currency))];
        EnsureWithin(request, charges, discounts);

        return new PricingAnswer(charges, discounts);
    }

    private static PricedCharge Charge(ChargeAnswer? charge, string currency)
    {
        if (charge is not { Kind: { } kind, AmountMinor: { } minor } || !OpenCode.Is(kind))
            throw new NotPricedException("it answered with a charge of no kind or no amount");
        if (kind == ChargeKind.Tip.Value)
            throw new NotPricedException("it answered with a tip, which is the customer's own to give");
        if (charge.TaxCategory is { } category && !OpenCode.Is(category))
            throw new NotPricedException("it answered with a charge whose tax category is no code");

        return new PricedCharge(ChargeKind.Of(kind), Positive(minor, currency), charge.TaxCategory);
    }

    private static DiscountItem Discount(DiscountAnswer? discount, string currency)
    {
        if (discount is not { Kind: { } kind, AmountMinor: { } minor } || !OpenCode.Is(kind))
            throw new NotPricedException("it answered with a discount of no kind or no amount");
        if (discount is { ProductId: not null, Charge: not null })
            throw new NotPricedException("it answered with a discount off a product and a charge at once");
        if (discount.Charge is { } charge && !OpenCode.Is(charge))
            throw new NotPricedException("it answered with a discount off a charge of no kind");

        return new DiscountItem(
            kind,
            Positive(minor, currency),
            discount.ProductId is { } product ? new ProductId(product) : null,
            discount.Charge is { } named ? ChargeKind.Of(named) : null);
    }

    /// <summary>What <see cref="Order.Place"/> would throw on, found while it is still the service's fault.</summary>
    private static void EnsureWithin(
        PricingRequest request,
        IReadOnlyList<PricedCharge> charges,
        IReadOnlyList<DiscountItem> discounts)
    {
        Dictionary<ProductId, decimal> lines = request.Lines.ToDictionary(l => l.Product, l => l.Amount.Amount);
        Dictionary<ChargeKind, decimal> charged = charges.ToDictionary(c => c.Kind, c => c.Amount.Amount);

        // The order's own come off what the lines' have left, whichever way round they are listed (ADR-339).
        decimal offLines = 0m;
        foreach (DiscountItem discount in discounts)
        {
            bool within = discount switch
            {
                { Product: { } product } => Take(lines, product, discount.Amount.Amount),
                { Charge: { } kind } => Take(charged, kind, discount.Amount.Amount),
                _ => true
            };
            if (!within)
                throw new NotPricedException("it answered with a discount above what it is off, or off nothing here");

            offLines += discount is { Charge: null } ? discount.Amount.Amount : 0m;
        }

        if (offLines > request.Subtotal.Amount)
            throw new NotPricedException("it answered with discounts above what the goods cost");
    }

    private static bool Take<TKey>(Dictionary<TKey, decimal> left, TKey key, decimal amount)
        where TKey : notnull
    {
        if (!left.TryGetValue(key, out decimal had) || amount > had)
            return false;

        left[key] = had - amount;
        return true;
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
            throw new NotPricedException($"it answered {(int)response.StatusCode} with no JSON this reads", e);
        }
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient http,
        HttpRequestMessage message,
        CancellationToken ct)
    {
        try
        {
            return await http.SendAsync(message, ct);
        }
        // ExecutionRejectedException is the pipeline's own refusal: a timeout, an open circuit, the limiter.
        catch (Exception e) when (e is HttpRequestException or ExecutionRejectedException ||
            (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new NotPricedException("it did not answer within the budget", e);
        }
    }

    private static Money Positive(long minor, string currency)
    {
        decimal amount = minor / UnitsInOne(currency);

        return minor > 0 && amount < OrderAmounts.Ceiling
            ? Money.Of(amount, currency)
            : throw new NotPricedException("it answered with an amount that is not above zero, or that no order holds");
    }

    private static long Minor(Money money) => decimal.ToInt64(money.Amount * UnitsInOne(money.Currency));

    private static bool TryMinor(Money money, out long minor)
    {
        bool fits = money.Amount * UnitsInOne(money.Currency) <= long.MaxValue;
        minor = fits ? Minor(money) : 0;
        return fits;
    }

    private static decimal UnitsInOne(string currency) =>
        Enumerable.Repeat(10m, CurrencyMinorUnits.Of(currency)).Aggregate(1m, (power, ten) => power * ten);
}
