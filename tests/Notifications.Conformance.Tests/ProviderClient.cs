using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Notifications.Conformance.Tests;

/// <summary>What a provider answered: its status, and its body where that is a JSON object.</summary>
public sealed record Answer(HttpStatusCode Status, JsonElement? Body)
{
    /// <summary>The member's text, or null where the body has none.</summary>
    public string? Text(string name) =>
        Body is { } body && body.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}

/// <summary>One message offered for sending; its id is the idempotency key, so a replay keeps it.</summary>
public sealed record Message(Guid Id, string To, string Text, DateTimeOffset ExpiresAt)
{
    /// <summary>Text in more than one script, over two lines, which the document says a message may hold.</summary>
    public const string Plain = "Conformance check\nПроверка соответствия";

    public static Message Of(string number) =>
        new(Guid.CreateVersion7(), number, Plain, DateTimeOffset.UtcNow.AddHours(1));
}

/// <summary>
/// The caller's half of the neutral protocol, written from <c>docs/protocols/sms-provider-v1.yaml</c> and not from
/// the adapter, so the suite and the adapter are two readings of one document (ADR-270).
/// </summary>
public sealed class ProviderClient(HttpClient http, string apiKey)
{
    /// <summary>A client with no redirect followed, since the document names none.</summary>
    public static HttpClient Http(Uri address) =>
        new(new SocketsHttpHandler { AllowAutoRedirect = false })
        {
            BaseAddress = address,
            Timeout = Figures.RequestTimeout
        };

    public Task<Answer> SendAsync(Message message, CancellationToken ct) => SendWithKeyAsync(message, apiKey, ct);

    /// <summary>The same message with another bearer key in place of the provider's, or with none.</summary>
    public Task<Answer> SendWithKeyAsync(Message message, string? otherApiKey, CancellationToken ct)
    {
        HttpRequestMessage request = new(HttpMethod.Put, $"v1/messages/{message.Id}")
        {
            Content = new StringContent(Body(message).ToJsonString(), Encoding.UTF8, "application/json")
        };

        return AskAsync(request, otherApiKey, ct);
    }

    /// <summary>The read of <c>readMessage</c>: what the provider holds under the id (ADR-294).</summary>
    public Task<Answer> ReadAsync(Guid id, CancellationToken ct) => ReadWithKeyAsync(id, apiKey, ct);

    /// <summary>The same read with another bearer key in place of the provider's, or with none.</summary>
    public Task<Answer> ReadWithKeyAsync(Guid id, string? otherApiKey, CancellationToken ct) =>
        AskAsync(new HttpRequestMessage(HttpMethod.Get, $"v1/messages/{id}"), otherApiKey, ct);

    private async Task<Answer> AskAsync(HttpRequestMessage request, string? otherApiKey, CancellationToken ct)
    {
        using (request)
        {
            string path = request.RequestUri!.ToString();
            if (otherApiKey is not null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", otherApiKey);

            try
            {
                using HttpResponseMessage response = await http.SendAsync(request, ct);

                return new Answer(response.StatusCode, Object(await response.Content.ReadAsStringAsync(ct)));
            }
            // The timeout is the client's own cancellation.
            catch (Exception e) when (e is HttpRequestException ||
                (e is OperationCanceledException && !ct.IsCancellationRequested))
            {
                throw new ConformanceException(
                    $"{request.Method} {path} got no answer the caller would read: {e.Message}");
            }
        }
    }

    private static JsonObject Body(Message message) => new()
    {
        ["to"] = message.To,
        ["text"] = message.Text,
        ["expiresAt"] = message.ExpiresAt.ToString("O")
    };

    private static JsonElement? Object(string text)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(text);

            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            // No body, or one that is not JSON: a check that needs a member then says which is missing.
            return null;
        }
    }
}
