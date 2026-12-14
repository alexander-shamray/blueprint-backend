using Common.Application;

namespace Ordering.Application.Orders.Pricing;

/// <summary>Text a customer sends that a carrier's label, a screen and a log line all print (ADR-213).</summary>
internal static class CustomerText
{
    /// <summary>No line break and no bidirectional override, which would forge or hide part of it.</summary>
    /// <remarks>Null and blank pass: §6.4's <c>NotEmpty</c> refuses a required part, and a blank optional one is
    /// stored as none.</remarks>
    internal static bool IsVisible(string? part) =>
        string.IsNullOrWhiteSpace(part) || ThirdPartyText.Recordable(part, int.MaxValue);
}
