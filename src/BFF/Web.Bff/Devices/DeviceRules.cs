// Removed with: Notifications
using System.Buffers.Text;

namespace Web.Bff.Devices;

/// <summary>ADR-117's bounds on a registration, as this host checks them before the hop.</summary>
/// <remarks>
/// Notifications' <c>DeviceLimits</c> owns each value and checks it again, since the BFF is not all that can reach
/// the method; these are its contract as devices.proto's comments state it, not a second decision (ADR-117).
/// </remarks>
public static class DeviceRules
{
    /// <summary>The two providers a token belongs to.</summary>
    public static readonly IReadOnlyList<string> Platforms = ["fcm", "apns"];

    public const int MaxAppIdLength = 255;

    public const int MaxTokenLength = 1024;

    /// <summary>Visible ASCII alone, so no bounded value can carry a space or a control character.</summary>
    public static bool IsPrintableAscii(string? value) =>
        !string.IsNullOrEmpty(value) && value.All(c => c is >= '!' and <= '~');

    public static bool IsAppId(string? value) => IsPrintableAscii(value) && value!.Length <= MaxAppIdLength;

    /// <summary>The text length of the installation key's 32 bytes as unpadded base64url (ADR-225).</summary>
    public const int KeyTextLength = 43;

    /// <summary>
    /// The URL-safe alphabet alone at exactly that length, checked first since <see cref="Base64Url"/> would also
    /// take padding and white space.
    /// </summary>
    public static bool IsKey(string? value) =>
        value is { Length: KeyTextLength } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') &&
        Base64Url.IsValid(value, out int decoded) &&
        decoded == 32;
}
