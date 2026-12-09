namespace Notifications.Conformance.Tests;

/// <summary>The figures of <c>docs/protocols/sms-provider-v1.yaml</c>, which the image does not carry.</summary>
public static class Figures
{
    public const string NumberPattern = @"^\+[1-9][0-9]{6,14}$";

    /// <summary>The suite's own bound on an answer, which the document does not state; it is no protocol figure.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);
}
