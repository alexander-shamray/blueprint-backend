namespace Common.Application;

/// <summary>A failure a handler returns rather than throws; <see cref="Type"/> selects the status (§10.5).</summary>
/// <remarks><see cref="Code"/> is a metric dimension, so its value set is closed (§10.5).</remarks>
public sealed record Error(string Code, string Description, ErrorType Type)
{
    /// <summary>What the refusal is about, where a client is to mark it; null where nothing is named.</summary>
    public ErrorIds? About { get; init; }

    /// <summary>What the refusal turns on, where a client may have words for it.</summary>
    public IReadOnlyList<ErrorText> Texts { get; init; } = [];

    public static Error NotFound(string code, string description) =>
        new(code, description, ErrorType.NotFound);

    public static Error Rule(string code, string description, ErrorIds? about = null) =>
        new(code, description, ErrorType.Rule) { About = about };

    public static Error Unavailable(string code, string description) =>
        new(code, description, ErrorType.Unavailable);
}

/// <summary>The ids a refusal is about, and the member of the problem that carries them (§10.5).</summary>
public sealed record ErrorIds(string Member, IReadOnlyList<Guid> Ids);

/// <summary>A value a refusal turns on, and the member of the problem that carries it (§10.5).</summary>
public sealed record ErrorText(string Member, string Value);

/// <summary>No Validation member: a malformed request never reaches a handler to return one (§10.5).</summary>
public enum ErrorType { NotFound, Rule, Unavailable }
