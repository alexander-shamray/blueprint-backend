using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Notifications.Conformance.Tests.Suite;

/// <summary>One way the reference provider breaks the protocol, so the check that should notice is seen to.</summary>
public enum Flaw
{
    None,
    AcceptsWith200,
    AcceptedStatusIsNotAccepted,
    RefusesNonLatinText,
    RedirectsTheMessage,
    SendsToAnyNumber,
    RefusalHasNoStatus,
    TakesAnyKey,
    RemembersARefusedKey,
    AnswersAReplayToAnyKey,
    ForgetsAcceptedIds,
    ForgetsRefusedIds,
    ReadHasNoStatus,
    ReadsAnUnknownIdAsDelivered,
    ReadAnswers204
}

/// <summary>
/// A provider that keeps what it was sent and serves the whole protocol, which the simulator's mappings cannot: the
/// suite's own positive control, and with a <see cref="Flaw"/> its negative one (ADR-270).
/// </summary>
/// <remarks>Scripted by the number's prefix, as §14.1's simulator is.</remarks>
public sealed class ReferenceProvider : IAsyncDisposable
{
    public const string ApiKey = "not-a-real-key";
    public const string RefusedNumber = "+99920000000";

    private readonly WebApplication _app;
    private readonly Flaw _flaw;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (int Status, JsonObject Body)> _answers = [];

    private ReferenceProvider(WebApplication app, Flaw flaw)
    {
        _app = app;
        _flaw = flaw;
    }

    public Uri Address { get; private set; } = new("http://127.0.0.1/");

    public static async Task<ReferenceProvider> StartAsync(Flaw flaw)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        WebApplication app = builder.Build();
        ReferenceProvider provider = new(app, flaw);

        app.MapPut("/v1/messages/{id}", (HttpRequest request, string id) => provider.SendAsync(request, id));
        app.MapGet("/v1/messages/{id}", (HttpRequest request, string id) => provider.Read(request, id));

        await app.StartAsync();
        provider.Address = new Uri(app.Urls.First() + "/");

        return provider;
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    private bool Knows(HttpRequest request) =>
        _flaw == Flaw.TakesAnyKey || request.Headers.Authorization.ToString() == $"Bearer {ApiKey}";

    // The document's rule: a repeat is answered as the first accepted or refused request was, and a 401 is neither.
    private async Task<IResult> SendAsync(HttpRequest request, string id)
    {
        using StreamReader reader = new(request.Body);
        string sent = await reader.ReadToEndAsync(request.HttpContext.RequestAborted);

        lock (_gate)
        {
            bool answered = _answers.TryGetValue(id, out (int Status, JsonObject Body) before);

            if (!Knows(request) && !(answered && _flaw == Flaw.AnswersAReplayToAnyKey))
            {
                if (_flaw == Flaw.RemembersARefusedKey)
                    _answers[id] = (StatusCodes.Status401Unauthorized, []);

                return Results.Unauthorized();
            }

            if (answered)
                return Results.Json(before.Body, statusCode: before.Status);

            if (_flaw == Flaw.RedirectsTheMessage && !request.Query.ContainsKey("again"))
                return Results.Redirect($"{request.Path}?again", preserveMethod: true);

            JsonObject message = JsonNode.Parse(sent)!.AsObject();
            string text = message["text"]!.GetValue<string>();
            if (_flaw == Flaw.RefusesNonLatinText && text.Any(c => c > 'ÿ'))
                return Results.Json(new JsonObject(), statusCode: StatusCodes.Status400BadRequest);

            (int status, JsonObject answer) = Decide(message["to"]!.GetValue<string>());
            bool forgotten = status == StatusCodes.Status422UnprocessableEntity
                ? _flaw == Flaw.ForgetsRefusedIds
                : _flaw == Flaw.ForgetsAcceptedIds;
            if (!forgotten)
                _answers[id] = (status, answer);

            return Results.Json(answer, statusCode: status);
        }
    }

    // The document's read: 404 for an id it holds no status under, and the key is asked before the id.
    private IResult Read(HttpRequest request, string id)
    {
        if (!Knows(request))
            return Results.Unauthorized();

        lock (_gate)
        {
            bool accepted = _answers.TryGetValue(id, out (int Status, JsonObject Body) held) &&
                held.Status == StatusCodes.Status202Accepted;
            if (!accepted && _flaw != Flaw.ReadsAnUnknownIdAsDelivered)
                return Results.NotFound();

            return _flaw switch
            {
                Flaw.ReadHasNoStatus => Results.Json(new JsonObject()),
                Flaw.ReadAnswers204 => Results.NoContent(),
                _ => Results.Json(new JsonObject { ["status"] = accepted ? "accepted" : "delivered" })
            };
        }
    }

    private (int, JsonObject) Decide(string to)
    {
        if (to.StartsWith("+9992", StringComparison.Ordinal) && _flaw != Flaw.SendsToAnyNumber)
        {
            return (
                StatusCodes.Status422UnprocessableEntity,
                _flaw == Flaw.RefusalHasNoStatus ? [] : new JsonObject { ["status"] = "refused" });
        }

        return (
            _flaw == Flaw.AcceptsWith200 ? StatusCodes.Status200OK : StatusCodes.Status202Accepted,
            new JsonObject { ["status"] = _flaw == Flaw.AcceptedStatusIsNotAccepted ? "queued" : "accepted" });
    }
}
