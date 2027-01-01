// Removed with: Ordering
namespace Web.Bff.Persistence;

/// <summary>The two kinds of payment action, Payments' <c>PaymentAction</c>'s, held by a check constraint.</summary>
/// <remarks>Copied, as §4.2 lets the BFF reach no Payments type; a kind outside them is dropped (ADR-248).</remarks>
public static class PaymentActionKinds
{
    public const string Redirect = "redirect";

    public const string Display = "display";

    public static bool IsKnown(string? kind) => kind is Redirect or Display;
}
