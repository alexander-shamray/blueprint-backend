using Common.Assistant;
using Common.Assistant.Anthropic;

namespace Web.Bff.Assistant;

/// <summary>The <c>Assistant</c> section: the provider, the core's limits and this host's per customer.</summary>
/// <remarks>
/// No key here holds a credential, and <see cref="AssistantRuntime"/> refuses one named like it (AI assistant design
/// §9). The core owns each limit's default but <see cref="MaxCallers"/>, whose default is this host's (ADR-204).
/// </remarks>
public sealed class AssistantOptions
{
    public const string SectionName = "Assistant";

    public const string Off = "off";

    public const string Anthropic = "anthropic";

    /// <summary><see cref="ScriptedReplyProvider"/>: no key, and Development only (ADR-156).</summary>
    public const string Scripted = "scripted";

    private static readonly AssistantLimits Defaults = new();

    /// <summary>
    /// <c>off</c>, <c>anthropic</c> or <c>scripted</c>; unset is off, which builds no provider (design §9.1).
    /// </summary>
    public string? Provider { get; set; }

    /// <summary>
    /// True on ADR-153's release: the host serves the assistant and its health alone, and registers neither the
    /// projection's bus nor the upload store, so that pod holds no broker account and no store pair (ADR-223).
    /// </summary>
    public bool Only { get; set; }

    /// <summary>The model the Anthropic provider asks; the adapter's constant, which loads nothing of it.</summary>
    public string Model { get; set; } = AnthropicSettings.DefaultModel;

    public string Effort { get; set; } = AnthropicSettings.DefaultEffort;

    /// <summary>The conversations, turns and scans one customer may start a minute: this host's limit.</summary>
    public int TurnsPerMinute { get; set; } = 10;

    /// <summary>The tokens one customer's turns and scans may spend in a UTC day (ADR-204, ADR-369).</summary>
    public long DailyTokensPerCustomer { get; set; } = 1_000_000;

    /// <summary>The tokens every customer's turns and scans together may spend in a UTC day (ADR-204).</summary>
    public long DailyTokensForHost { get; set; } = 50_000_000;

    /// <summary>The event streams one customer may hold open at once (ADR-204).</summary>
    public int StreamsPerCustomer { get; set; } = 8;

    public int MaxSteps { get; set; } = Defaults.MaxSteps;

    public int MaxOutputTokens { get; set; } = Defaults.MaxOutputTokens;

    public long ConversationTokenBudget { get; set; } = Defaults.ConversationTokenBudget;

    public int MaxConversations { get; set; } = Defaults.MaxConversations;

    /// <summary>
    /// The customers one replica holds conversations for: this host's, as the core's suits a console with one caller
    /// (ADR-204).
    /// </summary>
    public int MaxCallers { get; set; } = 256;

    /// <summary>
    /// The characters one customer's conversations may hold together, which with <see cref="MaxCallers"/> bounds what
    /// the replica holds (ADR-208).
    /// </summary>
    public long CallerHistoryChars { get; set; } = Defaults.CallerHistoryChars;

    /// <summary>How long an untouched conversation stays in this replica's memory (docs/personal-data.md).</summary>
    public TimeSpan IdleTimeout { get; set; } = Defaults.IdleTimeout;

    /// <summary>Whether a customer may scan their fridge with a camera; off by default (ADR-369).</summary>
    public bool PhotoScan { get; set; }

    /// <summary>
    /// The days the model provider keeps what it is sent, 0 for none, as the operator checked it with the provider;
    /// the host refuses to start with <see cref="PhotoScan"/> on and this unset, since the notice states it (ADR-369).
    /// </summary>
    public int? PhotoRetentionDays { get; set; }

    /// <summary>The frames one customer may send a minute (ADR-369).</summary>
    public int FramesPerMinute { get; set; } = 30;

    /// <summary>How long a scan's list of products is held from when it was opened (docs/personal-data.md).</summary>
    public TimeSpan ScanLifetime { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>
    /// The provider in effect, or an exception naming the key when the value is not one or is <c>scripted</c> outside
    /// Development, where a fixed reply would answer a real customer (ADR-156).
    /// </summary>
    public string ProviderInEffect(IHostEnvironment environment)
    {
        string? configured = Provider?.Trim();

        return configured?.ToLowerInvariant() switch
        {
            null or "" or Off => Off,
            Anthropic => Anthropic,
            Scripted when environment.IsDevelopment() => Scripted,
            Scripted => throw new InvalidOperationException(
                $"{SectionName}:Provider is '{Scripted}' in {environment.EnvironmentName}; it runs only in " +
                $"{Environments.Development} (ADR-156)."),
            _ => throw new InvalidOperationException(
                $"{SectionName}:Provider is '{configured}'; it takes '{Off}', '{Anthropic}' or '{Scripted}'.")
        };
    }

    /// <summary><see cref="Only"/>, read before the container is built, since it decides what is registered.</summary>
    public static bool ServesAlone(IConfiguration configuration) =>
        configuration.GetValue<bool>($"{SectionName}:{nameof(Only)}");

    /// <summary>The core's limits, or an exception naming the first key that is not positive.</summary>
    public AssistantLimits Limits()
    {
        Positive(TurnsPerMinute, nameof(TurnsPerMinute));
        Positive(DailyTokensPerCustomer, nameof(DailyTokensPerCustomer));
        Positive(DailyTokensForHost, nameof(DailyTokensForHost));
        Positive(StreamsPerCustomer, nameof(StreamsPerCustomer));
        Positive(MaxSteps, nameof(MaxSteps));
        Positive(MaxOutputTokens, nameof(MaxOutputTokens));
        Positive(ConversationTokenBudget, nameof(ConversationTokenBudget));
        Positive(MaxConversations, nameof(MaxConversations));
        Positive(MaxCallers, nameof(MaxCallers));
        Positive(CallerHistoryChars, nameof(CallerHistoryChars));
        Positive(IdleTimeout.Ticks, nameof(IdleTimeout));
        Positive(FramesPerMinute, nameof(FramesPerMinute));
        Positive(ScanLifetime.Ticks, nameof(ScanLifetime));

        return new AssistantLimits
        {
            MaxSteps = MaxSteps,
            MaxOutputTokens = MaxOutputTokens,
            ConversationTokenBudget = ConversationTokenBudget,
            MaxConversations = MaxConversations,
            MaxCallers = MaxCallers,
            CallerHistoryChars = CallerHistoryChars,
            IdleTimeout = IdleTimeout
        };
    }

    /// <summary>What a customer is told of their photos, or an exception where nobody said how long they are kept.
    /// </summary>
    public string PhotoNotice(string provider)
    {
        string shop = "This shop does not store your photos: each is held in memory until it is answered and then " +
            $"dropped, and the list of what was found is forgotten about {Math.Ceiling(ScanLifetime.TotalMinutes)} " +
            "minutes after the scan is opened.";

        if (provider == Scripted)
            return $"This is a development server: it sends your photos nowhere, and its answer is made up. {shop}";

        string kept = PhotoRetentionDays switch
        {
            0 => "does not keep them once it has answered",
            > 0 and { } days => $"keeps what it is sent for up to {days} days",
            _ => throw new InvalidOperationException(
                $"{SectionName}:{nameof(PhotoScan)} is on and {SectionName}:{nameof(PhotoRetentionDays)} is not a " +
                "number of days, 0 or more: check how long the provider keeps what it is sent, and state it, " +
                "because the customer is told (ADR-369).")
        };

        return "Each photo is sent to Anthropic, the company whose model reads it, with the names of the products " +
            $"you buy regularly unless you switched that list off. Anthropic {kept}. {shop} Point the camera at " +
            "the food, and keep people, papers and medicines out of the picture.";
    }

    private static void Positive(long value, string key)
    {
        if (value <= 0)
            throw new InvalidOperationException($"{SectionName}:{key} must be positive.");
    }
}
