namespace Ordering.Domain.Common;

/// <summary>A code whose values a deployment or a pricing rule names and this service does not list: a tax category,
/// a charge's kind, what a discount was (ADR-337, ADR-339).</summary>
public static class OpenCode
{
    public const int MaxLength = 50;

    /// <summary>Lower case alone, so two sides cannot spell one code two ways.</summary>
    public static bool Is(string code) =>
        code.Length is > 0 and <= MaxLength
        && code.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');
}
