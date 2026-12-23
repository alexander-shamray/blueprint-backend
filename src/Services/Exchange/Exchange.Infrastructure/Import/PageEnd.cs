namespace Exchange.Infrastructure.Import;

/// <summary>How a try at one page ended.</summary>
public enum PageEnd
{
    Taken,

    /// <summary>The connector no longer holds the read or the cursor.</summary>
    CursorLost,

    Failed
}
