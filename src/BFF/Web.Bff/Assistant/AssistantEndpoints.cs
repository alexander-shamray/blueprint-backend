using System.Globalization;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Common.Application;
using Common.Assistant;
using Common.Assistant.Protocol;
using Common.Assistant.Tools;
using Common.Web;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Http.Metadata;

namespace Web.Bff.Assistant;

/// <summary>The AI assistant design's §5.1 protocol at <c>/v1/assistant</c>, for a signed-in customer.</summary>
/// <remarks>
/// With the assistant off only the status route is mapped, so every other path is a 404 and nothing can open a
/// conversation (AI assistant design §9.1). <c>POST …/confirmations</c> is reserved (design §6.3) and stays a 404.
/// </remarks>
public static class AssistantEndpoints
{
    /// <summary>The longest message a customer may send, in characters.</summary>
    public const int MaxTextLength = 4_000;

    /// <summary>The most catalogue entries a client may send.</summary>
    public const int MaxCatalogue = 200;

    /// <summary>The most client tools a conversation may carry.</summary>
    public const int MaxClientTools = 32;

    /// <summary>The longest locale tag, in characters.</summary>
    public const int MaxLocaleLength = 35;

    /// <summary>The longest catalogue id, label, place and help, in characters.</summary>
    public static readonly (int Id, int Label, int Where, int Help) CatalogueLimits = (64, 128, 256, 1_000);

    /// <summary>The longest client tool title, description and serialised input schema, in characters.</summary>
    public static readonly (int Title, int Description, int Schema) ToolLimits = (128, 1_000, 4_096);

    /// <summary>
    /// The characters a conversation's client tools come to together, every name, title, description and serialised
    /// schema, since the conversation holds them for its life (ADR-395).
    /// </summary>
    public const int MaxClientToolsLength = 32 * 1024;

    /// <summary>The longest serialised turn context and host options, in characters.</summary>
    public const int MaxObjectLength = 4_096;

    /// <summary>The largest body a route takes, a scan's frame aside, so no field reaches a prompt unbounded.</summary>
    public const long MaxBodyBytes = 128 * 1024;

    /// <summary>The 409's <c>code</c> for a turn sent while the last one runs (§10.5).</summary>
    public const string TurnRunningCode = "assistant.turn_running";

    /// <summary>The 429's <c>code</c> when this host's limiter refuses; the gateway's carries none (§10.5).</summary>
    public const string RateLimitedCode = "assistant.rate_limited";

    /// <summary>The 429's <c>code</c> when the store cannot make room for a conversation (§10.5).</summary>
    public const string ConversationsFullCode = "assistant.conversations_full";

    /// <summary>The 429's <c>code</c> once the customer's or the host's daily token budget is spent.</summary>
    public const string DailyLimitCode = "assistant.daily_limit";

    /// <summary>The rate limiter policy on the routes that start work: opening a conversation or a scan, and a turn.
    /// </summary>
    public const string StartPolicy = "assistant-start";

    /// <summary>The limiter policy bounding the event streams one customer holds open (ADR-204).</summary>
    public const string StreamPolicy = "assistant-stream";

    /// <summary>Inside <c>ServiceOptions.OperationTimeout</c>, so the stream ends before a 504 does.</summary>
    public static readonly TimeSpan StreamLifetime = ServiceOptions.OperationTimeout - TimeSpan.FromSeconds(5);

    /// <summary>The reconnection delay the stream asks of a client (§10.7).</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(1);

    // The protocol's own options, so a client's mirror reads the shape the golden files pin (ADR-149).
    private static readonly JsonSerializerOptions Json = new(JsonSerializerOptions.Web);

    private static readonly JsonDocumentOptions Unique = new() { AllowDuplicateProperties = false };

    public static void MapAssistantEndpoints(this WebApplication app)
    {
        AssistantRuntime runtime = app.Services.GetRequiredService<AssistantRuntime>();

        RouteGroupBuilder group = app
            .MapGroup("/v1/assistant")
            .WithTags("Assistant")
            // Fail closed at the group (§11.4); the caller below is the principal's, never the request's (§10.7).
            .RequireAuthorization()
            .WithMetadata(new BodyLimit(MaxBodyBytes));

        group.MapGet(
            "/",
            async (CancellationToken ct) =>
                runtime.Core is { } on ? await on.StatusAsync(ct) : AssistantStatus.Off);

        if (runtime.Core is not { } core)
            return;

        TurnCredential credential = app.Services.GetRequiredService<TurnCredential>();

        if (runtime.PhotoNotice is { } notice)
            group.MapPhotoScan(runtime.Spend, notice);

        group
            .MapPost(
                "/conversations",
                Results<Ok<ConversationOpened>, ProblemHttpResult, ValidationProblem> (
                    OpenConversation? request,
                    ICurrentUser user) =>
                {
                    if (Invalid(request) is { } problem)
                        return problem;

                    if (Spent(runtime.Spend, user) is { } spent)
                        return spent;

                    try
                    {
                        return core.Open(CallerOf(user), request!) is { } session
                            ? TypedResults.Ok(new ConversationOpened(session.Id))
                            : TypedResults.Problem(
                                statusCode: StatusCodes.Status429TooManyRequests,
                                title: "Too many conversations",
                                detail: "No conversation can be opened while those held are running a turn; " +
                                    "try again later.",
                                extensions: new Dictionary<string, object?> { ["code"] = ConversationsFullCode });
                    }
                    catch (ToolRefusedException refused)
                    {
                        return NotValid("clientTools", refused.Message);
                    }
                })
            .RequireRateLimiting(StartPolicy);

        group.MapGet(
            "/conversations/{id}",
            Results<Ok<ConversationView>, ProblemHttpResult> (string id, ICurrentUser user) =>
                Held(core, user, id) is { } session
                    ? TypedResults.Ok(session.View())
                    : Unknown(id));

        group
            .MapPost(
                "/conversations/{id}/turns",
                Results<Accepted, ProblemHttpResult, ValidationProblem> (
                    string id,
                    StartTurn? request,
                    HttpContext context,
                    ICurrentUser user) =>
                {
                    if (Held(core, user, id) is not { } session)
                        return Unknown(id);

                    if (request is null || string.IsNullOrWhiteSpace(request.Text) ||
                        request.Text.Length > MaxTextLength)
                    {
                        return NotValid("text", $"A turn needs text, at most {MaxTextLength} characters.");
                    }

                    if (request.Locale is { } locale && BadLocale(locale))
                        return NotValid("locale", LocaleWhy);

                    // The context rides in the prompt beside the text and the host options replace the conversation's,
                    // so each is held to the open route's rule rather than to the body limit alone.
                    if (BadObject(request.Context))
                        return NotValid("context", ObjectWhy("context"));

                    if (BadObject(request.HostOptions))
                        return NotValid("hostOptions", ObjectWhy("hostOptions"));

                    if (Spent(runtime.Spend, user) is { } spent)
                        return spent;

                    // The turn outlives this request, so what it may ask for as the customer goes with it (ADR-365).
                    TurnStart started = credential.Under(
                        context.Request.Headers.Authorization.FirstOrDefault(),
                        () => session.Start(request));

                    // A conversation deleted or swept since Find above answers as an unknown one.
                    return started switch
                    {
                        TurnStart.Started => TypedResults.Accepted((string?)null),
                        TurnStart.Closed => Unknown(id),
                        _ => TypedResults.Problem(
                            statusCode: StatusCodes.Status409Conflict,
                            title: "A turn is running",
                            detail: "Wait for the running turn to end, or cancel it.",
                            extensions: new Dictionary<string, object?> { ["code"] = TurnRunningCode }),
                    };
                })
            .RequireRateLimiting(StartPolicy);

        group.MapGet(
            "/conversations/{id}/events",
            async Task (string id, long? after, HttpContext context, ICurrentUser user, CancellationToken ct) =>
            {
                if (Held(core, user, id) is not { } session)
                {
                    await Unknown(id).ExecuteAsync(context);

                    return;
                }

                await StreamAsync(context, session, ParseLastEventId(context) ?? after ?? 0, ct);
            })
            .RequireRateLimiting(StreamPolicy);

        group.MapPost(
            "/conversations/{id}/tool-results",
            Results<NoContent, ProblemHttpResult, ValidationProblem> (
                string id,
                ClientToolResult? result,
                ICurrentUser user) =>
            {
                if (Held(core, user, id) is not { } session)
                    return Unknown(id);

                if (result is null || result.CallId is null || result.Ok is null || result.Content is null)
                {
                    string field = result switch
                    {
                        null => "body",
                        { CallId: null } => "callId",
                        { Ok: null } => "ok",
                        _ => "content",
                    };

                    return NotValid(field, "Send callId, ok and content.");
                }

                return session.TryAnswer(result)
                    ? TypedResults.NoContent()
                    : TypedResults.Problem(
                        statusCode: StatusCodes.Status404NotFound,
                        title: "No such tool call",
                        detail: result.CallId);
            });

        group.MapPost(
            "/conversations/{id}/cancel",
            Results<NoContent, ProblemHttpResult> (string id, ICurrentUser user) =>
            {
                if (Held(core, user, id) is not { } session)
                    return Unknown(id);

                session.Cancel();

                return TypedResults.NoContent();
            });

        group.MapDelete(
            "/conversations/{id}",
            Results<NoContent, ProblemHttpResult> (string id, ICurrentUser user) =>
                user.TryGetId(out _) && core.Delete(CallerOf(user), id) ? TypedResults.NoContent() : Unknown(id));
    }

    // A subject that is not a GUID holds no conversation, so a route answers it as it does a stranger (§11.4).
    private static AssistantSession? Held(AssistantCore core, ICurrentUser user, string id) =>
        user.TryGetId(out _) ? core.Find(CallerOf(user), id) : null;

    // The subject alone: the core sends no caller to the provider, and a display name would be personal data.
    private static Caller CallerOf(ICurrentUser user)
    {
        string subject = user.Id.ToString();

        return new Caller(subject, subject);
    }

    // Read before work starts, so a turn already running finishes and is counted when it ends (ADR-204).
    internal static ProblemHttpResult? Spent(AssistantSpend spend, ICurrentUser user) =>
        spend.Check(CallerOf(user).Id) switch
        {
            BudgetSpent.Customer => BudgetProblem("This customer has spent the assistant's daily allowance."),
            BudgetSpent.Host => BudgetProblem("The assistant has spent its daily allowance for every customer."),
            _ => null
        };

    private static ProblemHttpResult BudgetProblem(string detail) =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status429TooManyRequests,
            title: "Daily budget spent",
            detail: detail + " It resets at midnight UTC.",
            extensions: new Dictionary<string, object?> { ["code"] = DailyLimitCode });

    // ADR-108's shape: the stream ends inside the deadline and the client reconnects from Last-Event-ID.
    private static async Task StreamAsync(
        HttpContext context,
        AssistantSession session,
        long afterId,
        CancellationToken ct)
    {
        HttpResponse response = context.Response;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-store";
        response.Headers["X-Accel-Buffering"] = "no";
        context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        using CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lifetime.CancelAfter(StreamLifetime);

        await response.WriteAsync($"retry: {(int)RetryAfter.TotalMilliseconds}\n\n", ct);
        await response.Body.FlushAsync(ct);

        try
        {
            await SseFormatter.WriteAsync(Events(session, afterId, lifetime.Token), response.Body, lifetime.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // The lifetime, not the client: the response ends and EventSource reconnects.
        }
    }

    private static async IAsyncEnumerable<SseItem<string>> Events(
        AssistantSession session,
        long afterId,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach ((long id, AssistantEvent value) in session.Events(afterId, ct))
        {
            yield return new SseItem<string>(JsonSerializer.Serialize(value, value.GetType(), Json), value.EventName)
            {
                EventId = id.ToString(CultureInfo.InvariantCulture)
            };
        }
    }

    private static ValidationProblem? Invalid(OpenConversation? request)
    {
        (string Field, string Why)? error = request switch
        {
            null => ("body", "The body is not a conversation to open."),
            { Client: null } => ("client", "Send client, its name and version."),
            _ when string.IsNullOrWhiteSpace(request.Locale) => ("locale", "Send locale, a BCP 47 tag such as en-GB."),
            { Catalogue: null } => ("catalogue", "Send catalogue, empty when the client has none."),
            { Catalogue.Count: > MaxCatalogue } => ("catalogue", $"A catalogue holds at most {MaxCatalogue} entries."),
            { ClientTools: null } => ("clientTools", "Send clientTools, empty when the client has none."),
            _ when request.Catalogue.Any(e => e is null || Blank(e.Id) || Blank(e.Label) || Blank(e.Help) ||
                Blank(e.Where)) => ("catalogue", "Every catalogue entry needs id, label, where and help."),
            _ when request.ClientTools.Any(t => t is null || t.Name is null || Blank(t.Title) ||
                Blank(t.Description) || t.InputSchema is null || t.Annotations is null) =>
                ("clientTools", "Every client tool needs name, title, description, inputSchema and annotations."),
            _ => Bounded(request)
        };

        return error is { } e ? NotValid(e.Field, e.Why) : null;
    }

    // The catalogue and the client tools reach the provider with the host's own weight (the system block and the tool
    // definitions), so a caller who posts the route directly must not write instructions there: every text is short
    // and holds no line break or control character, and the client tools are few.
    private static (string Field, string Why)? Bounded(OpenConversation request)
    {
        if (BadLocale(request.Locale))
            return ("locale", LocaleWhy);

        if (request.ClientTools.Count > MaxClientTools)
            return ("clientTools", $"A conversation takes at most {MaxClientTools} client tools.");

        if (BadObject(request.HostOptions))
            return ("hostOptions", ObjectWhy("hostOptions"));

        (int id, int label, int where, int help) = CatalogueLimits;

        if (request.Catalogue.Any(e => Over(e.Id, id) || Over(e.Label, label) || Over(e.Where, where) ||
            Over(e.Help, help)))
        {
            return ("catalogue", "A catalogue entry's id, label, where and help are short single lines.");
        }

        (int title, int description, int schema) = ToolLimits;

        if (request.ClientTools.Any(t => HasControl(t.Name) || Over(t.Title, title) ||
            Over(t.Description, description) ||
            BadJson(t.InputSchema, schema)))
        {
            return (
                "clientTools",
                "A client tool's name is on one line, and its title, description and input schema short, on one line.");
        }

        return request.ClientTools.Sum(t => t.Name.Length + t.Title.Length + t.Description.Length +
            t.InputSchema.ToJsonString().Length) > MaxClientToolsLength
            ? ("clientTools", $"The client tools come to at most {MaxClientToolsLength} characters together.")
            : null;
    }

    internal static readonly string LocaleWhy =
        $"A locale is a tag of at most {MaxLocaleLength} characters on one line.";

    // The open route and a turn both carry a locale, and a turn's replaces the conversation's for the turns after it,
    // so a blank one is refused on both rather than kept.
    internal static bool BadLocale(string locale) =>
        string.IsNullOrWhiteSpace(locale) || locale.Length > MaxLocaleLength || HasControl(locale);

    // An optional object a client sends: short once serialised, and holding no control character in a name or value.
    private static bool BadObject(JsonObject? node) => node is not null && BadJson(node, MaxObjectLength);

    private static string ObjectWhy(string field) =>
        $"{field} is an object of at most {MaxObjectLength} characters, each name once and each value on one line.";

    // Read from a parse of its own: walking the request's node would build its whole tree, which a conversation then
    // holds (ADR-395). A name sent twice and an unpaired surrogate throw, here and at any later reader.
    private static bool BadJson(JsonObject node, int limit)
    {
        try
        {
            string text = node.ToJsonString();

            if (text.Length > limit)
                return true;

            using JsonDocument parsed = JsonDocument.Parse(text, Unique);

            return JsonHasControl(parsed.RootElement);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return true;
        }
    }

    // The serialised JSON escapes a line break, but the provider's model reads the string it stands for: a schema's
    // description and a context's value are free text, so every name and string value meets the other fields' rule.
    private static bool JsonHasControl(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => value.EnumerateObject().Any(p => HasControl(p.Name) || JsonHasControl(p.Value)),
        JsonValueKind.Array => value.EnumerateArray().Any(JsonHasControl),
        JsonValueKind.String => HasControl(value.GetString()!),
        _ => false
    };

    private static bool Over(string text, int limit) => text.Length > limit || HasControl(text);

    // A blank id or label passes Over and writes a catalogue line with nothing in it, so blank is refused as missing.
    private static bool Blank(string? text) => string.IsNullOrWhiteSpace(text);

    // IsControl misses the Unicode line and paragraph separators, which a model reads as a line break all the same.
    internal static bool IsControl(char c) =>
        char.IsControl(c) ||
        CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;

    private static bool HasControl(string text) => text.Any(IsControl);

    // §10.5's validation row: a field-keyed errors member, the shape Common.Web writes for a ValidationException.
    internal static ValidationProblem NotValid(string field, string why) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [why] }, detail: why);

    // Routing applies it to the server's body limit, below Kestrel's default, which no prompt needs (ADR-151).
    internal sealed record BodyLimit(long? MaxRequestBodySize) : IRequestSizeLimitMetadata;

    // Another customer's id answers as an unknown one does, so an id reveals nothing (§10.7).
    private static ProblemHttpResult Unknown(string id) =>
        TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "No such conversation", detail: id);

    private static long? ParseLastEventId(HttpContext context) =>
        long.TryParse(
            context.Request.Headers["Last-Event-ID"].FirstOrDefault(),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out long value)
            ? value
            : null;
}
