using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Shipping.Conformance.Tests.Suite;

/// <summary>One way the reference carrier breaks the protocol, so the check that should notice is seen to.</summary>
public enum Flaw
{
    None,
    TrackingNumberLinks,
    ReferenceIsTooLong,
    AnswerIsTooLarge,
    RedirectsTheBooking,
    ReplayBooksAnother,
    OneReferenceForAll,
    RefusesAnUnnamedMember,
    RefusalHasNoCode,
    BookingMemberIsNoText,
    CancellationCodeIsNoText,
    TakesAnyKey,
    RemembersARefusedKey,
    AnswersAReplayToAnyKey,
    CancelsOnce,
    CancelsACollectedParcel,
    NeverDelivers,
    ListsTheNewestEventAlone,
    NewIdsAtEachRead,
    OneIdForAll,
    EventHasNoOffset,
    EventIsAhead,
    AnyReferenceHasEvents
}

/// <summary>
/// A carrier that keeps what it was sent and serves the whole protocol, which the simulator's mappings cannot: the
/// suite's own positive control, and with a <see cref="Flaw"/> its negative one (ADR-275).
/// </summary>
/// <remarks>Scripted by the postal code, as §14.1's simulator is; a parcel moves one step at each read.</remarks>
public sealed class ReferenceCarrier : IAsyncDisposable
{
    public const string ApiKey = "not-a-real-key";
    public const string RefusedCode = "REF-REFUSED";
    public const string MovingCode = "REF-MOVING";

    private static readonly string[] Course = ["collected", "in_transit", "delivered"];
    private static readonly string[] Named = ["shipmentId", "orderId", "address"];

    private readonly WebApplication _app;
    private readonly Flaw _flaw;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (int Status, JsonObject Body)> _answers = [];
    private readonly Dictionary<string, Parcel> _parcels = [];
    private int _read;

    private ReferenceCarrier(WebApplication app, Flaw flaw)
    {
        _app = app;
        _flaw = flaw;
    }

    private sealed class Parcel(bool moves)
    {
        public bool Moves { get; } = moves;

        public List<(string Id, string Status, DateTimeOffset At)> Events { get; } = [];
    }

    public Uri Address { get; private set; } = new("http://127.0.0.1/");

    public static async Task<ReferenceCarrier> StartAsync(Flaw flaw)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        WebApplication app = builder.Build();
        ReferenceCarrier carrier = new(app, flaw);

        app.MapPost("/v1/shipments", (HttpRequest request) => carrier.Keyed(request, carrier.Book));
        app.MapPost(
            "/v1/shipments/{reference}/cancel",
            (HttpRequest request, string reference) => carrier.Keyed(request, _ => carrier.Cancel(reference)));
        app.MapGet(
            "/v1/shipments/{reference}/events",
            (HttpRequest request, string reference) =>
                carrier.Knows(request) ? carrier.Events(reference) : Results.Unauthorized());

        await app.StartAsync();
        carrier.Address = new Uri(app.Urls.First() + "/");

        return carrier;
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    private bool Knows(HttpRequest request) =>
        _flaw == Flaw.TakesAnyKey || request.Headers.Authorization.ToString() == $"Bearer {ApiKey}";

    // The document's rule for both writes: a repeated key answers as before, and a refused bearer key is no answer.
    private async Task<IResult> Keyed(HttpRequest request, Func<JsonObject, (int, JsonObject)> run)
    {
        string key = request.Headers["Idempotency-Key"].ToString();
        using StreamReader reader = new(request.Body);
        string sent = await reader.ReadToEndAsync(request.HttpContext.RequestAborted);

        lock (_gate)
        {
            bool answered = _answers.TryGetValue(key, out (int Status, JsonObject Body) before);

            if (!Knows(request) && !(answered && _flaw == Flaw.AnswersAReplayToAnyKey))
            {
                if (_flaw == Flaw.RemembersARefusedKey)
                    _answers[key] = (StatusCodes.Status401Unauthorized, []);

                return Results.Unauthorized();
            }

            if (answered)
                return Results.Json(before.Body, statusCode: before.Status);

            if (_flaw == Flaw.RedirectsTheBooking && !request.Query.ContainsKey("again"))
                return Results.Redirect($"{request.Path}?again", preserveMethod: true);

            (int status, JsonObject answer) = run(sent.Length == 0 ? [] : JsonNode.Parse(sent)!.AsObject());
            (Flaw flaw, string unread) = status switch
            {
                StatusCodes.Status201Created => (Flaw.BookingMemberIsNoText, "code"),
                StatusCodes.Status422UnprocessableEntity => (Flaw.BookingMemberIsNoText, "reference"),
                _ => (Flaw.CancellationCodeIsNoText, "code")
            };
            if (_flaw == flaw)
                answer[unread] = 0;

            if (_flaw is not (Flaw.ReplayBooksAnother or Flaw.CancelsOnce))
                _answers[key] = (status, answer);

            return Results.Json(answer, statusCode: status);
        }
    }

    private (int, JsonObject) Book(JsonObject body)
    {
        if (_flaw == Flaw.RefusesAnUnnamedMember && body.Any(member => !Named.Contains(member.Key)))
            return (StatusCodes.Status400BadRequest, []);

        string code = body["address"]!["postalCode"]!.GetValue<string>();
        if (code == RefusedCode)
        {
            return (
                StatusCodes.Status422UnprocessableEntity,
                _flaw == Flaw.RefusalHasNoCode
                    ? new JsonObject { ["status"] = "refused" }
                    : new JsonObject { ["status"] = "refused", ["code"] = "address_not_serviceable" });
        }

        string reference = _flaw switch
        {
            Flaw.OneReferenceForAll => "ref_1",
            Flaw.ReferenceIsTooLong => $"ref_{new string('1', Figures.MaxReferenceLength)}",
            _ => $"ref_{_parcels.Count + 1}"
        };
        _parcels[reference] = new Parcel(moves: code == MovingCode);

        JsonObject answer = new()
        {
            ["status"] = "booked",
            ["reference"] = reference,
            ["trackingNumber"] = _flaw == Flaw.TrackingNumberLinks ? "https://carrier.invalid/1" : "REF 0001-𞤀"
        };
        if (_flaw == Flaw.AnswerIsTooLarge)
            answer["label"] = new string('0', Figures.MaxAnswerBytes);

        return (StatusCodes.Status201Created, answer);
    }

    private (int, JsonObject) Cancel(string reference)
    {
        Parcel? parcel = _parcels.GetValueOrDefault(reference);
        if (parcel is null || (parcel.Events.Count > 0 && _flaw != Flaw.CancelsACollectedParcel))
            return (StatusCodes.Status409Conflict, new JsonObject { ["status"] = "too_late" });

        if (_flaw == Flaw.CancelsOnce)
            _parcels.Remove(reference);

        return (StatusCodes.Status200OK, new JsonObject { ["status"] = "cancelled" });
    }

    private IResult Events(string reference)
    {
        lock (_gate)
        {
            if (!_parcels.TryGetValue(reference, out Parcel? parcel))
            {
                if (_flaw != Flaw.AnyReferenceHasEvents)
                    return Results.NotFound();

                parcel = new Parcel(moves: true);
            }

            _read++;
            List<(string Id, string Status, DateTimeOffset At)> events = parcel.Events;
            int steps = _flaw == Flaw.NeverDelivers ? Course.Length - 1 : Course.Length;
            if (parcel.Moves && events.Count < steps)
                events.Add(($"evt_{events.Count + 1}", Course[events.Count], DateTimeOffset.UtcNow));

            return Results.Json(new JsonObject
            {
                ["events"] = new JsonArray([
                    .. (_flaw == Flaw.ListsTheNewestEventAlone ? events.TakeLast(1) : events).Select(Listed)])
            });
        }
    }

    private JsonNode Listed((string Id, string Status, DateTimeOffset At) happened) => new JsonObject
    {
        ["id"] = _flaw switch
        {
            Flaw.NewIdsAtEachRead => $"{happened.Id}_{_read}",
            Flaw.OneIdForAll => "evt",
            _ => happened.Id
        },
        ["status"] = happened.Status,
        ["occurredAt"] = _flaw switch
        {
            Flaw.EventHasNoOffset => happened.At.ToString("s", CultureInfo.InvariantCulture),
            Flaw.EventIsAhead => happened.At.AddHours(1).ToString("O"),
            _ => happened.At.ToString("O")
        }
    };
}
