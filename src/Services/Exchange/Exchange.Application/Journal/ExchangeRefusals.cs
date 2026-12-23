namespace Exchange.Application.Journal;

/// <summary>Why this service refuses a record itself, before its owner sees it (ADR-368).</summary>
public static class ExchangeRefusals
{
    /// <summary>The record is not what the protocol gives, so no owner could be asked.</summary>
    public const string RecordMalformed = "exchange.record_malformed";

    /// <summary>A figure of a product the seller does not have.</summary>
    public const string ProductUnknown = "exchange.product_unknown";
}
