using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using PspSimulator;

namespace Payments.Conformance.Tests.Suite;

/// <summary>One way the reference provider breaks the protocol, so the check that should notice is seen to.</summary>
public enum Flaw
{
    None,
    ReplayOpensAnother,
    KeyReuseTaken,
    ErasedPayerRefused,
    RedirectsInClear,
    ReadForgetsWrites,
    DeclineHasNoCode,
    UnknownReferenceReads,
    KeyFindsNothing,
    SignsWithAnotherSecret,
    StampsLate,
    NotifiesAnotherAmount,
    NewEventOnRedelivery,
    NeverSendsAgain,
    RefundNotifiedUnnamed,
    StatesNoHoldYetApprovesAHold
}

/// <summary>
/// A channel that keeps what it was sent and serves the whole protocol, which the simulator's mappings cannot:
/// the suite's own positive control, and with a <see cref="Flaw"/> its negative one (ADR-259).
/// </summary>
/// <remarks>§14.1's simulator scripts a payment by its amount's last two digits, and so does this.</remarks>
public sealed class ReferenceProvider : IProviderDriver, IAsyncDisposable
{
    private const int Attempts = 4;
    private const string Captured = "captured";

    private readonly WebApplication _app;
    private readonly Flaw _flaw;
    private readonly bool _holds;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (string Figures, int Status, JsonObject Body)> _answers = [];
    private readonly Dictionary<string, JsonObject> _payments = [];
    private readonly Dictionary<string, string> _byKey = [];
    private int _opened;

    private ReferenceProvider(WebApplication app, Flaw flaw, bool holds)
    {
        _app = app;
        _flaw = flaw;
        _holds = holds;
    }

    public Uri Address { get; private set; } = new("http://127.0.0.1/");

    /// <summary>Where and how it calls back, set once the listener is up.</summary>
    public (HttpClient Listener, string Channel, string Secret)? CallsBack { get; set; }

    /// <summary>With <paramref name="holds"/> false it states no hold and words an approval captured.</summary>
    public static async Task<ReferenceProvider> StartAsync(Flaw flaw, bool holds = true)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        WebApplication app = builder.Build();
        ReferenceProvider provider = new(app, flaw, holds);

        app.MapGet(
            "/v2/capabilities",
            () => Results.Json(new
            {
                holdBeforeCapture = holds && flaw != Flaw.StatesNoHoldYetApprovesAHold,
                partialCapture = true,
                partialRefund = true,
                @void = true,
                readByKey = true
            }));
        app.MapPost("/v2/payments", (HttpRequest request) => provider.Keyed(request, "start", provider.Start));
        app.MapGet("/v2/payments/{reference}", provider.Read);
        app.MapGet("/v2/starts/{key}", provider.Find);
        app.MapPost(
            "/v2/payments/{reference}/capture",
            (HttpRequest request, string reference) =>
                provider.Keyed(request, "capture", body => provider.Capture(reference, body)));
        app.MapPost(
            "/v2/payments/{reference}/void",
            (HttpRequest request, string reference) => provider.Keyed(request, "void", _ => provider.Void(reference)));
        app.MapPost(
            "/v2/payments/{reference}/refunds",
            (HttpRequest request, string reference) =>
                provider.Keyed(request, "refund", body => provider.Refund(reference, body)));

        await app.StartAsync();
        provider.Address = new Uri(app.Urls.First() + "/");

        return provider;
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    public async Task ReportAsync(string reference, string kind, CancellationToken ct)
    {
        // An approval is the provider's to word, whatever it is asked: one that charges in one step takes the money.
        bool approved = kind is ProviderSide.Authorised or Captured;
        string worded = approved ? _holds ? ProviderSide.Authorised : Captured : kind;

        JsonObject payment;
        lock (_gate)
        {
            payment = _payments[reference];
            payment["status"] = worded;
            payment["authorisedMinor"] = approved ? Amount(payment) : 0;
            payment["capturedMinor"] = worded == Captured ? Amount(payment) : 0;
        }

        await NotifyAsync(reference, worded, Amount(payment), null, ct);
    }

    public async Task SettleAsync(string reference, Guid refundId, string kind, CancellationToken ct)
    {
        long amount;
        lock (_gate)
        {
            JsonObject refund = _payments[reference]["refunds"]!.AsArray()
                .Select(node => node!.AsObject())
                .Single(node => node["refundId"]!.GetValue<string>() == refundId.ToString());
            refund["status"] = kind == ProviderSide.RefundSucceeded ? "succeeded" : "failed";
            amount = refund["amountMinor"]!.GetValue<long>();
        }

        await NotifyAsync(reference, kind, amount, refundId, ct);
    }

    // The README's sender: one event id, sent again while the answer is 409, 429 or none.
    private async Task NotifyAsync(string reference, string kind, long amount, Guid? refund, CancellationToken ct)
    {
        (HttpClient listener, string channel, string secret) =
            CallsBack ?? throw new InvalidOperationException("The reference provider was not told where to call back.");
        string eventId = ProviderSide.NewEventId();

        for (int attempt = 1; attempt <= Attempts; attempt++)
        {
            if (_flaw == Flaw.NewEventOnRedelivery)
                eventId = ProviderSide.NewEventId();

            string body = NotificationSigner.Body(
                eventId,
                reference,
                kind,
                _flaw == Flaw.NotifiesAnotherAmount ? amount + 1 : amount,
                "EUR",
                refund is null || _flaw == Flaw.RefundNotifiedUnnamed ? null : $"\"refundId\":\"{refund}\"");
            using HttpRequestMessage request = NotificationSigner.Request(
                channel,
                _flaw == Flaw.SignsWithAnotherSecret ? secret + "-other" : secret,
                body,
                _flaw == Flaw.StampsLate ? DateTimeOffset.UtcNow.AddMinutes(-10) : null);

            try
            {
                using HttpResponseMessage response = await listener.SendAsync(request, ct);
                if (response.StatusCode == HttpStatusCode.NoContent || _flaw == Flaw.NeverSendsAgain)
                    return;
            }
            catch (HttpRequestException)
            {
                // No answer is the README's "send it again", like the two answers that say so.
                if (_flaw == Flaw.NeverSendsAgain)
                    return;
            }
        }
    }

    // The document's rule for every write: a key repeated with its figures answers as before, and with others 409.
    private async Task<IResult> Keyed(HttpRequest request, string act, Func<JsonObject, (int, JsonObject)> run)
    {
        using StreamReader reader = new(request.Body);
        string figures = await reader.ReadToEndAsync(request.HttpContext.RequestAborted);
        string key = $"{act}|{request.Path}|{request.Headers["Idempotency-Key"]}";
        JsonObject body = figures.Length == 0 ? [] : JsonNode.Parse(figures)!.AsObject();

        lock (_gate)
        {
            if (_answers.TryGetValue(key, out (string Figures, int Status, JsonObject Body) before)
                && _flaw != Flaw.ReplayOpensAnother)
            {
                bool erased = act == "start" && _flaw != Flaw.ErasedPayerRefused &&
                    IsErasedReplay(before.Figures, body);

                return before.Figures == figures || erased || _flaw == Flaw.KeyReuseTaken
                    ? Results.Json(before.Body, statusCode: before.Status)
                    : Results.StatusCode(StatusCodes.Status409Conflict);
            }

            (int status, JsonObject answer) = run(body);
            _answers[key] = (figures, status, answer);
            if (act == "start" && answer["reference"] is { } reference)
                _byKey[request.Headers["Idempotency-Key"].ToString()] = reference.GetValue<string>();

            return Results.Json(answer, statusCode: status);
        }
    }

    // The document's one exception: the nil payer, with every other figure as the first start had it.
    private static bool IsErasedReplay(string first, JsonObject body)
    {
        if (body["payerId"]?.GetValue<string>() != Guid.Empty.ToString())
            return false;

        JsonObject before = JsonNode.Parse(first)!.AsObject();
        before["payerId"] = Guid.Empty.ToString();
        return JsonNode.DeepEquals(before, body);
    }

    private (int, JsonObject) Start(JsonObject body)
    {
        long amount = body["amountMinor"]!.GetValue<long>();
        long script = amount % 100;
        if (script == 1)
        {
            return (
                StatusCodes.Status402PaymentRequired,
                _flaw == Flaw.DeclineHasNoCode
                    ? new JsonObject { ["status"] = "declined" }
                    : new JsonObject { ["status"] = "declined", ["code"] = "card_declined" });
        }

        string reference = $"ref_{script:00}_{++_opened}";
        string status = script switch
        {
            3 or 4 => "pending",
            6 => "captured",
            _ => "authorised"
        };
        _payments[reference] = new JsonObject
        {
            ["reference"] = reference,
            ["status"] = status,
            ["authorisedMinor"] = status == "pending" ? 0 : amount,
            ["capturedMinor"] = status == "captured" ? amount : 0,
            ["currency"] = body["currency"]!.GetValue<string>(),
            ["refunds"] = new JsonArray(),
            ["amount"] = amount
        };

        JsonObject answer = new()
        {
            ["status"] = status == "pending" ? "action_required" : status,
            ["reference"] = reference
        };
        if (status == "pending")
        {
            string payload = $"{(_flaw == Flaw.RedirectsInClear ? "http" : "https")}://pay.invalid/{reference}";
            answer["action"] = new JsonObject { ["kind"] = "redirect", ["payload"] = payload };
            answer["expiresAt"] = DateTimeOffset.UtcNow.AddHours(1).ToString("O");
        }

        return (StatusCodes.Status201Created, answer);
    }

    private (int, JsonObject) Capture(string reference, JsonObject body)
    {
        if (_flaw != Flaw.ReadForgetsWrites)
        {
            _payments[reference]["status"] = "captured";
            _payments[reference]["capturedMinor"] = body["amountMinor"]!.GetValue<long>();
        }

        return (StatusCodes.Status200OK, new JsonObject { ["status"] = "captured" });
    }

    private (int, JsonObject) Void(string reference)
    {
        _payments[reference]["status"] = "voided";

        return (StatusCodes.Status200OK, new JsonObject { ["status"] = "voided" });
    }

    private (int, JsonObject) Refund(string reference, JsonObject body)
    {
        JsonObject payment = _payments[reference];
        bool waits = Amount(payment) % 100 == 8;
        payment["refunds"]!.AsArray().Add(new JsonObject
        {
            ["refundId"] = body["refundId"]!.GetValue<string>(),
            ["status"] = waits ? "accepted" : "succeeded",
            ["amountMinor"] = body["amountMinor"]!.GetValue<long>()
        });

        return waits
            ? (StatusCodes.Status202Accepted, new JsonObject { ["status"] = "accepted" })
            : (StatusCodes.Status201Created, new JsonObject { ["status"] = "succeeded" });
    }

    private IResult Read(string reference)
    {
        lock (_gate)
        {
            if (_payments.TryGetValue(reference, out JsonObject? payment))
                return Results.Text(View(payment), "application/json");

            return _flaw == Flaw.UnknownReferenceReads
                ? Results.Json(new { reference, status = "authorised", authorisedMinor = 0, capturedMinor = 0 })
                : Results.NotFound();
        }
    }

    private IResult Find(string key)
    {
        lock (_gate)
        {
            return _flaw != Flaw.KeyFindsNothing && _byKey.TryGetValue(key, out string? reference)
                ? Results.Text(View(_payments[reference]), "application/json")
                : Results.NotFound();
        }
    }

    // The payment as the document's PaymentView, less the amount this provider keeps for itself.
    private static string View(JsonObject payment)
    {
        JsonObject view = JsonNode.Parse(payment.ToJsonString())!.AsObject();
        view.Remove("amount");

        return view.ToJsonString();
    }

    private static long Amount(JsonObject payment) => payment["amount"]!.GetValue<long>();
}
