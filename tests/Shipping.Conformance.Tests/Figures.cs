namespace Shipping.Conformance.Tests;

/// <summary>The figures of <c>docs/protocols/carrier-v1.yaml</c>, which the image carries without the document.</summary>
public static class Figures
{
    public const int MaxReferenceLength = 64;
    public const int MaxTrackingNumberLength = 64;
    public const int MaxCodeLength = 100;
    public const int MaxEventIdLength = 100;
    public const int MaxEvents = 200;
    public const int MaxAnswerBytes = 131072;

    public const string TrackingNumberPattern =
        @"^(?!.*  )[\p{Lu}\p{Ll}\p{Lt}\p{Lo}\p{Nd}]" +
        @"([-_ \p{Lu}\p{Ll}\p{Lt}\p{Lo}\p{Nd}]*[\p{Lu}\p{Ll}\p{Lt}\p{Lo}\p{Nd}])?$";

    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(8);

    public static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(5);
}
