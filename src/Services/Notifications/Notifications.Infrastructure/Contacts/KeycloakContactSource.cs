using System.Globalization;
using System.Net;
using System.Text.Json;
using Notifications.Application.Contacts;
using Notifications.Application.Delivery;

namespace Notifications.Infrastructure.Contacts;

/// <summary>The client half of ADR-052's contact read, over Keycloak's admin API.</summary>
/// <remarks>
/// Binds <c>enabled</c>, the mailbox and its flag, the locale (ADR-052, ADR-086), and while an SMS provider is named
/// the number, its flag and its date (ADR-270, ADR-408); no more. A transient outcome escapes to the caller.
/// </remarks>
internal sealed class KeycloakContactSource(
    HttpClient http,
    ContactMetrics metrics,
    DeliveryChannels channels,
    TimeProvider clock)
    : IContactSource
{
    /// <summary>The pinned Keycloak's error for an id its realm holds no user under.</summary>
    private const string UserNotFound = "User not found";

    /// <summary>The attributes Keycloak's own <c>phone</c> scope maps, so a realm with numbers has them.</summary>
    private const string NumberAttribute = "phoneNumber";

    private const string VerifiedAttribute = "phoneNumberVerified";

    /// <summary>The epoch second the number's proof lapses at, written by the telephone sign-in (ADR-408).</summary>
    private const string VerifiedUntilAttribute = "phoneNumberVerifiedUntil";

    public async Task<ContactLookup> GetAsync(Guid customerId, CancellationToken ct)
    {
        if (customerId == Guid.Empty)
            throw new ArgumentException("The empty id is no customer.", nameof(customerId));

        using HttpRequestMessage message = new(HttpMethod.Get, $"users/{customerId:D}");
        using HttpResponseMessage response = await http.SendAsync(message, ct);

        // No such user, which the disabled and the contactless below join (ADR-052, ADR-313); a wrong realm or route
        // is a 404 too, and is thrown, as a deployment fault taken for an answer would end every customer's work.
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return await IsNoSuchUserAsync(response, ct)
                ? new ContactLookup.NoSuchCustomer()
                : throw new HttpRequestException(
                    "Keycloak answered the contact read with a 404 that is no answer about a user.",
                    inner: null,
                    HttpStatusCode.NotFound);
        }

        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            metrics.Refused();

            throw new ContactSourceRefusedException(
                $"Keycloak refused this host's token with {(int)response.StatusCode} (ADR-052).");
        }

        // A redirect lands here too: none is followed, so a token that reads every user goes nowhere else.
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"Keycloak answered the contact read with {(int)response.StatusCode}.",
                inner: null,
                response.StatusCode);
        }

        using JsonDocument user = await ParseAsync(response, ct);

        return Contact(user.RootElement);
    }

    private ContactLookup Contact(JsonElement user)
    {
        if (user.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Keycloak answered the contact read with no user.");

        if (!user.TryGetProperty("enabled", out JsonElement enabled) ||
            enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new InvalidOperationException("Keycloak answered a user with no boolean enabled.");
        }

        // An account taken back from somebody is most often a disabled one, and Keycloak still answers its mailbox.
        if (!enabled.GetBoolean())
            return new ContactLookup.NoSuchCustomer();

        // An address nobody proved is anyone's to set, a stolen session's included, so it is no mailbox (ADR-086).
        string? mailbox = Email(user) is { } email && !string.IsNullOrWhiteSpace(email) && Verified(user)
            ? email
            : null;
        string? number = channels.Sms ? Number(user) : null;

        // A proved number is a contact alone while a provider is named: a telephone sign-up holds no mailbox (ADR-313).
        return mailbox is not null || number is { Length: > 0 }
            ? new ContactLookup.Found(mailbox, Locale(user), number)
            : new ContactLookup.NoSuchCustomer();
    }

    private static bool Verified(JsonElement user) =>
        user.TryGetProperty("emailVerified", out JsonElement verified) &&
        verified.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? verified.GetBoolean()
            : throw new InvalidOperationException("Keycloak answered a user with no boolean emailVerified.");

    // The field, never the value: a mailbox in a message is what a log carries (§13.4).
    private static string? Email(JsonElement user)
    {
        if (!user.TryGetProperty("email", out JsonElement email) || email.ValueKind == JsonValueKind.Null)
            return null;

        if (email.ValueKind != JsonValueKind.String)
            throw new InvalidOperationException("Keycloak answered a user whose email is not a string.");

        string value = email.GetString()!;

        return value.Length <= ContactLimits.MaxEmailLength
            ? value
            : throw new InvalidOperationException(
                $"Keycloak answered an email longer than {ContactLimits.MaxEmailLength}.");
    }

    // Dropped, never refused, when it is not one tag of the shape: an absent locale is an answer (ADR-052).
    private static string? Locale(JsonElement user) =>
        Attribute(user, "locale") is { } locale && LanguageTag.IsOne(locale) ? locale : null;

    // One nobody proved, or not E.164, is no number and no fault: the mailbox beside it stands (ADR-270). So is one
    // whose proof has lapsed or has no date, since a carrier may have given it to somebody else (ADR-408).
    private string Number(JsonElement user) =>
        Attribute(user, VerifiedAttribute) == "true" &&
        long.TryParse(
            Attribute(user, VerifiedUntilAttribute),
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out long until) &&
        clock.GetUtcNow().ToUnixTimeSeconds() < until &&
        Attribute(user, NumberAttribute) is { } number &&
        PhoneNumber.IsOne(number)
            ? number
            : ContactLimits.NoNumber;

    // Keycloak holds every attribute as a list; only a single string is one.
    private static string? Attribute(JsonElement user, string name) =>
        user.TryGetProperty("attributes", out JsonElement attributes) &&
        attributes.ValueKind == JsonValueKind.Object &&
        attributes.TryGetProperty(name, out JsonElement value) &&
        value.ValueKind == JsonValueKind.Array &&
        value.GetArrayLength() == 1 &&
        value[0].ValueKind == JsonValueKind.String
            ? value[0].GetString()
            : null;

    // Matched whole and never quoted, so a body that is not Keycloak's error is no answer and leaves no trace (§13.4).
    private static async Task<bool> IsNoSuchUserAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            await using Stream body = await response.Content.ReadAsStreamAsync(ct);
            using JsonDocument answer = await JsonDocument.ParseAsync(body, cancellationToken: ct);

            return answer.RootElement.ValueKind == JsonValueKind.Object &&
                answer.RootElement.TryGetProperty("error", out JsonElement error) &&
                error.ValueKind == JsonValueKind.String &&
                error.ValueEquals(UserNotFound);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // The parser's exception is dropped, as its message can quote the body (§13.4).
    private static async Task<JsonDocument> ParseAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            await using Stream body = await response.Content.ReadAsStreamAsync(ct);

            return await JsonDocument.ParseAsync(body, cancellationToken: ct);
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("Keycloak answered the contact read with no JSON body.");
        }
    }
}
