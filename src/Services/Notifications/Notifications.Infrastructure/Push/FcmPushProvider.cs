using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Notifications.Application.Push;
using Polly;

namespace Notifications.Infrastructure.Push;

/// <summary>The one place that speaks FCM's HTTP v1 API, for Android and the web.</summary>
/// <remarks>
/// The token travels in the body alone and leaves this class in nothing else: a fault becomes a
/// <see cref="PushUnavailableException"/> naming the delivery and the status, with none of FCM's words (ADR-117).
/// </remarks>
internal sealed class FcmPushProvider : IPushProvider
{
    /// <summary>The platform, and the provider tag every count carries.</summary>
    public const string Name = "fcm";

    internal const string ClientName = "notifications-fcm";

    private const string InvalidArgument = "INVALID_ARGUMENT";

    private const string AddressField = "message.token";

    // The message FCM's error reference shows for a malformed token, the one mark of an answer naming no field.
    private const string MalformedAnswer = "The registration token is not a valid FCM registration token";

    // The longest lifetime FCM takes; a notice's give-up age may be far longer.
    private static readonly TimeSpan LongestLifetime = TimeSpan.FromDays(28);

    private readonly FcmOptions _options;
    private readonly IHttpClientFactory _clients;
    private readonly FcmAccessTokens _tokens;
    private readonly PushMetrics _metrics;
    private readonly TimeProvider _clock;

    public FcmPushProvider(
        IOptions<FcmOptions> options,
        IHttpClientFactory clients,
        FcmAccessTokens tokens,
        PushMetrics metrics,
        TimeProvider clock)
    {
        _options = options.Value;
        _clients = clients;
        _tokens = tokens;
        _metrics = metrics;
        _clock = clock;
        Pipeline = new PushPipeline(Name, FcmHop.Budget, metrics, clock);
    }

    public string Platform => Name;

    public PushPipeline Pipeline { get; }

    public async Task<PushResult> SendAsync(OutboundPush push, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(push);

        try
        {
            return await Pipeline.Pipeline.ExecuteAsync(attempt => AttemptAsync(push, ct, attempt), ct);
        }
        // The pipeline's own refusals, an open circuit or a timeout, carry no word of FCM's.
        catch (ExecutionRejectedException e)
        {
            throw new PushUnavailableException(
                $"Delivery {push.DeliveryId} was not sent: {e.GetType().Name}.",
                PushFault.Transient,
                httpStatus: null);
        }
    }

    private async ValueTask<PushResult> AttemptAsync(
        OutboundPush push,
        CancellationToken caller,
        CancellationToken attempt)
    {
        HttpClient client = _clients.CreateClient(ClientName);
        bool sending = false;

        try
        {
            string accessToken = await _tokens.GetAsync(client, attempt);

            using HttpRequestMessage request = new(
                HttpMethod.Post,
                new Uri(PushAttempts.Directory(_options.BaseUrl!), $"v1/projects/{_options.ProjectId}/messages:send"))
            {
                Content = new StringContent(Message(push).ToJsonString(), Encoding.UTF8, "application/json")
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

            sending = true;
            using HttpResponseMessage response = await client.SendAsync(request, attempt);
            return await AnswerAsync(push, accessToken, response, attempt);
        }
        // The caller's, or an attempt timeout before the request, which the pipeline converts, counts and may retry.
        catch (OperationCanceledException) when (caller.IsCancellationRequested || !sending)
        {
            throw;
        }
        // Classified and counted where the answer was read.
        catch (PushUnavailableException)
        {
            throw;
        }
        catch (Exception e)
        {
            PushFault cause = PushAttempts.Classify(e, sending);
            _metrics.Unavailable(Name, cause);
            throw new PushUnavailableException(
                $"Delivery {push.DeliveryId} met {PushAttempts.Named(e)} {(sending ? "sending" : "authorising")}.",
                cause,
                httpStatus: null);
        }
    }

    // Sent no lifetime, Google keeps a push up to four weeks, long past the instant its notice is given up.
    private JsonObject Message(OutboundPush push)
    {
        double left = (push.GiveUpAt - _clock.GetUtcNow()).TotalSeconds;
        string lifetime = ((long)Math.Clamp(left, 0, LongestLifetime.TotalSeconds))
            .ToString(CultureInfo.InvariantCulture);

        return new()
        {
            ["message"] = new JsonObject
            {
                ["token"] = push.Token,
                ["notification"] = new JsonObject { ["title"] = push.Title, ["body"] = push.Body },
                ["data"] = PushAttempts.Link(push),
                ["android"] = new JsonObject
                {
                    ["collapse_key"] = push.CollapseKey,
                    ["ttl"] = $"{lifetime}s",
                    ["notification"] = new JsonObject { ["tag"] = push.CollapseKey }
                },
                ["webpush"] = new JsonObject
                {
                    ["headers"] = new JsonObject { ["Topic"] = push.CollapseKey, ["TTL"] = lifetime },
                    ["notification"] = new JsonObject { ["tag"] = push.CollapseKey }
                }
            }
        };
    }

    // FCM's errorCode decides, and the status only where none is given; INVALID_ARGUMENT is a fault unless the answer
    // says it is the token's, as FCM gives it for a malformed message as well (ADR-388).
    private async Task<PushResult> AnswerAsync(
        OutboundPush push,
        string accessToken,
        HttpResponseMessage response,
        CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
            return new PushResult.Accepted();

        int status = (int)response.StatusCode;
        (string? code, bool malformedToken) = await ErrorAsync(response, ct);

        PushRefusal? refusal = code switch
        {
            _ when status == 400 && malformedToken => PushRefusal.MalformedToken,
            "UNREGISTERED" => PushRefusal.Unregistered,
            "SENDER_ID_MISMATCH" => PushRefusal.InvalidToken,
            _ => null
        };

        if (refusal is { } reason)
        {
            _metrics.Refused(Name, reason);
            return new PushResult.Refused(reason);
        }

        PushFault cause = code switch
        {
            InvalidArgument => PushFault.Rejected,
            "THIRD_PARTY_AUTH_ERROR" => PushFault.TargetCredential,
            "QUOTA_EXCEEDED" or "UNAVAILABLE" => PushFault.Transient,

            // A 500 is no word that nothing was taken, and a push is not idempotent: §9.7 rule 4 retries none.
            "INTERNAL" => PushFault.Unconfirmed,
            _ => status switch
            {
                401 or 403 => PushFault.Credential,
                429 or 503 => PushFault.Transient,
                >= 500 => PushFault.Unconfirmed,
                _ => PushFault.Rejected
            }
        };

        // FCM gives a target's missing key a 401 too, and that is no word on this token.
        if (status == 401 && cause != PushFault.TargetCredential)
            _tokens.Invalidate(accessToken);

        _metrics.Unavailable(Name, cause);
        throw new PushUnavailableException($"Delivery {push.DeliveryId} met FCM's {status}.", cause, status);
    }

    // error.details[] holds FcmError's errorCode and BadRequest's fieldViolations; an answer that is not that shape
    // decides by its status alone.
    private static async Task<(string? Code, bool MalformedToken)> ErrorAsync(
        HttpResponseMessage response,
        CancellationToken ct)
    {
        try
        {
            await using Stream body = await response.Content.ReadAsStreamAsync(ct);
            using JsonDocument answer = await JsonDocument.ParseAsync(body, cancellationToken: ct);

            // Each level asked its kind first, since TryGetProperty throws on a non-object, as an intermediary sends.
            if (answer.RootElement.ValueKind != JsonValueKind.Object ||
                !answer.RootElement.TryGetProperty("error", out JsonElement error) ||
                error.ValueKind != JsonValueKind.Object ||
                !error.TryGetProperty("details", out JsonElement details) ||
                details.ValueKind != JsonValueKind.Array)
            {
                return default;
            }

            JsonElement[] objects = [.. details.EnumerateArray().Where(d => d.ValueKind == JsonValueKind.Object)];
            string? code = objects.Select(d => Text(d, "errorCode")).FirstOrDefault(c => c is not null);

            return (code, IsMalformedToken(error, code, objects));
        }
        catch (JsonException)
        {
            return default;
        }
    }

    // Where fields are named they decide, and every one must be the token; the message is read only where none is.
    private static bool IsMalformedToken(JsonElement error, string? code, JsonElement[] details)
    {
        string?[] fields =
        [
            .. details
                .Where(d => d.TryGetProperty("fieldViolations", out JsonElement v) &&
                    v.ValueKind == JsonValueKind.Array)
                .SelectMany(d => d.GetProperty("fieldViolations").EnumerateArray())
                .Select(v => Text(v, "field"))
        ];

        return fields.Length > 0
            ? fields.All(f => f == AddressField)
            : code == InvalidArgument && Text(error, "message") == MalformedAnswer;
    }

    private static string? Text(JsonElement holder, string name) =>
        holder.ValueKind == JsonValueKind.Object &&
        holder.TryGetProperty(name, out JsonElement value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
