namespace Notifications.Application.Contacts;

/// <summary>The E.164 shape a telephone number is held to before it is stored (ADR-269).</summary>
public static class PhoneNumber
{
    /// <summary>A plus sign and E.164's fifteen digits.</summary>
    public const int MaxLength = 16;

    /// <summary>The shortest number in international use is seven digits, its country code among them.</summary>
    private const int MinLength = 8;

    public static bool IsOne(string? value) =>
        value is { Length: >= MinLength and <= MaxLength } &&
        value[0] == '+' &&
        value[1] != '0' &&
        value.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0;
}
