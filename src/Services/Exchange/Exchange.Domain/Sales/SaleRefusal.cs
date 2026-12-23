namespace Exchange.Domain.Sales;

/// <summary>Why a document or a status was not taken, for the person who acts on it.</summary>
/// <param name="Reason">The connector's code, or one of this service's.</param>
public sealed record SaleRefusal(string Reason, string? Message)
{
    public const int MaxReasonLength = 100;

    /// <summary>The protocol's own width.</summary>
    public const int MaxMessageLength = 1000;

    /// <summary>A line's product has no identifier the source knows it by, so no document was sent.</summary>
    public const string ProductUnknown = "exchange.product_unknown";

    /// <summary>The source holds another document under this number.</summary>
    public const string NumberTaken = "exchange.number_taken";
}
