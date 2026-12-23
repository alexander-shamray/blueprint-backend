namespace Exchange.Application.Journal;

/// <summary>What a refusal is about within its flow.</summary>
/// <param name="Subject">The product's external identifier; empty where a record had none that could be read.</param>
/// <param name="Batch">The batch's code for stock, and empty for every other flow.</param>
public sealed record JournalKey(string Subject, string Batch)
{
    public const int MaxLength = 64;

    /// <summary>A key a row can hold, whatever a connector sent.</summary>
    /// <remarks>No space at the end, which SQL Server's comparison ignores and C#'s does not (ADR-368).</remarks>
    public static JournalKey Of(string? subject, string? batch = null) => new(Clip(subject), Clip(batch));

    private static string Clip(string? value) =>
        value is null ? "" : (value.Length <= MaxLength ? value : value[..MaxLength]).TrimEnd();
}

public sealed record JournalEntry(JournalKey Key, string Reason, string? Message)
{
    public const int MaxReasonLength = 100;
    public const int MaxMessageLength = 400;
}
