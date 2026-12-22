using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ErpSimulator;

/// <summary>The protocol's routes over one simulated ERP, which forgets everything when its process ends.</summary>
public sealed class ErpSimulatorApp
{
    /// <summary>Below the catalogue's length and SHOP-1's, so that a full read of either has two pages.</summary>
    public const int PageLimit = 5;

    /// <summary>How long a sale of the slow product waits for its first answer.</summary>
    public const string SlowAnswerKey = "Simulator:SlowAnswer";

    // A body with a member missing or of another kind is a 400, as a connector that reads it strictly answers.
    private static readonly JsonSerializerOptions Strict = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        NumberHandling = JsonNumberHandling.Strict
    };

    private readonly Lock _gate = new();
    private readonly ChangeLog<Product> _products = new();
    private readonly ChangeLog<Price> _prices = new();
    private readonly Dictionary<string, ErpLocation> _locations = new(StringComparer.Ordinal);
    private readonly TimeSpan _slowAnswer;

    private ErpSimulatorApp(TimeProvider time, TimeSpan slowAnswer)
    {
        _slowAnswer = slowAnswer;

        Fill(_products, Catalogue.Products, Catalogue.ChangedProducts, product => product.ExternalId);
        Fill(_prices, Catalogue.Prices, Catalogue.ChangedPrices, price => price.ExternalId);
        foreach ((string code, Catalogue.Batch[] stock) in Catalogue.Stock)
            _locations[code] = new ErpLocation(stock, Catalogue.ChangedStock, _products.Holds, time);
    }

    public static WebApplication Build(string[] args, TimeProvider time)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(args);
        WebApplication app = builder.Build();
        ErpSimulatorApp erp =
            new(time, app.Configuration.GetValue(SlowAnswerKey, TimeSpan.FromSeconds(30)));

        app.Use(erp.AdmitAsync);
        app.MapGet("/v1/capabilities", () => new Capabilities(true, true, true, true, PageLimit, ["EUR"]));
        app.MapGet("/v1/products", (string? after, int? limit) => erp.Read(erp._products, after, limit));
        app.MapGet("/v1/prices", (string? after, int? limit) => erp.Read(erp._prices, after, limit));

        RouteGroupBuilder location = app.MapGroup("/v1/locations/{code}");
        location.MapGet(
            "/stock",
            (string code, string after, int? limit) => erp.ReadStock(code, after, limit, snapshot: false));
        location.MapGet(
            "/stock/snapshot",
            (string code, string? after, int? limit) => erp.ReadStock(code, after, limit, snapshot: true));
        location.MapPut("/documents/{number:long:min(1)}", erp.PutDocumentAsync);
        location.MapPut("/documents/{number:long:min(1)}/status", erp.PutStatus);

        return app;
    }

    /// <summary>Any key will do, and none is a 401; the location that is down answers nothing else.</summary>
    private Task AdmitAsync(HttpContext context, RequestDelegate next)
    {
        string[] key = context.Request.Headers.Authorization.ToString().Split(' ', StringSplitOptions.TrimEntries);
        if (key is not ["Bearer", { Length: > 0 }])
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        }

        if (context.Request.Path.StartsWithSegments($"/v1/locations/{Catalogue.Down}", StringComparison.Ordinal))
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return Task.CompletedTask;
        }

        return next(context);
    }

    private IResult Read<T>(ChangeLog<T> log, string? after, int? limit)
    {
        if (limit < 1)
            return Results.BadRequest();

        lock (_gate)
        {
            Cursor? cursor = after is null ? Cursor.None : Cursor.Read(after);
            if (cursor is not { ReadId: null } from || from.Position > log.Last)
                return Results.StatusCode(StatusCodes.Status410Gone);

            IReadOnlyList<KeyValuePair<long, T>> changed = log.After(from.Position);
            KeyValuePair<long, T>[] page = [.. changed.Take(Math.Min(limit ?? PageLimit, PageLimit))];
            bool more = page.Length < changed.Count;

            return Results.Ok(new Page<T>(
                [.. page.Select(entry => entry.Value)],
                Cursor.OfChange(more ? page[^1].Key : log.Last),
                more));
        }
    }

    private IResult ReadStock(string code, string? after, int? limit, bool snapshot)
    {
        if (limit < 1)
            return Results.BadRequest();

        lock (_gate)
        {
            if (!_locations.TryGetValue(code, out ErpLocation? location))
                return Results.NotFound();

            int size = Math.Min(limit ?? PageLimit, PageLimit);
            StockPage? page = (after is null ? Cursor.None : Cursor.Read(after)) switch
            {
                { ReadId: { } read, Position: var offset } => location.Continue(read, (int)offset, snapshot, size),
                { Position: var position } when after is null || !snapshot => location.Start(position, snapshot, size),
                _ => null
            };

            return page is null ? Results.StatusCode(StatusCodes.Status410Gone) : Results.Ok(page);
        }
    }

    private async Task<IResult> PutDocumentAsync(string code, long number, JsonObject body, CancellationToken ct)
    {
        if (ReadBody<Document>(body) is not { } document || !document.Lines.All(IsRead))
            return Results.BadRequest();

        (int Status, Refusal? Refusal, bool First) answer;
        lock (_gate)
        {
            if (!_locations.TryGetValue(code, out ErpLocation? location))
                return Refused(new Refusal("unknown-location", $"There is no location {code}."));

            answer = location.Put(number, body, document);
        }

        // Posted already, so the caller that stopped waiting is answered at once when it asks again.
        if (answer is { First: true, Refusal: null } && document.Lines.Any(l => l.ExternalId == Catalogue.Slow))
            await Task.Delay(_slowAnswer, ct);

        return answer.Refusal is { } refusal ? Refused(refusal) : Results.StatusCode(answer.Status);
    }

    private IResult PutStatus(string code, long number, JsonObject body)
    {
        if (ReadBody<DocumentStatus>(body) is not { Status: "delivered" or "cancelled" } sent)
            return Results.BadRequest();

        lock (_gate)
        {
            Refusal? refusal = _locations.TryGetValue(code, out ErpLocation? location)
                ? location.PutStatus(number, sent.Status)
                : new Refusal("unknown-location", $"There is no location {code}.");

            return refusal is null ? Results.NoContent() : Refused(refusal);
        }
    }

    private static IResult Refused(Refusal refusal) =>
        Results.Json(refusal, statusCode: StatusCodes.Status422UnprocessableEntity);

    // Nullable, since the serialiser holds a member to its annotation and not a list's element.
    private static bool IsRead(Line? line) =>
        line is not null &&
        ErpLocation.IsQuantity(line.Quantity) &&
        line.Batches.All(b => b is { } batch && ErpLocation.IsQuantity(batch.Quantity));

    private static T? ReadBody<T>(JsonObject body)
        where T : class
    {
        try
        {
            return body.Deserialize<T>(Strict);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void Fill<T>(ChangeLog<T> log, T[] records, T[] changes, Func<T, string> key)
    {
        foreach (T record in records)
            log.Set(key(record), record);

        log.Script(() =>
        {
            foreach (T record in changes)
                log.Set(key(record), record);
        });
    }
}
