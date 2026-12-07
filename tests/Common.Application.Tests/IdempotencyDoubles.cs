using System.Collections.Concurrent;

namespace Common.Application.Tests;

/// <summary>An in-memory, token-checked store whose call log is the assertion surface for §8.5's paths.</summary>
internal sealed class RecordingIdempotencyStore : IIdempotencyStore
{
    private readonly ConcurrentDictionary<string, Held> _entries = new();

    /// <summary>Every call, in order.</summary>
    public List<string> Calls { get; } = [];

    /// <summary>The <see cref="CancellationToken"/> each call was handed, by call name.</summary>
    public Dictionary<string, CancellationToken> Tokens { get; } = [];

    /// <summary>Set to throw from <see cref="CompleteAsync"/>, for the hold case.</summary>
    public Exception? CompleteFault { get; set; }

    /// <summary>The token the last successful claim handed back.</summary>
    public string? MintedToken { get; private set; }

    /// <summary>The token the last complete or release was called with.</summary>
    public string? WrittenUnder { get; private set; }

    /// <summary>The lease the last claim asked for.</summary>
    public TimeSpan? ClaimedFor { get; private set; }

    /// <summary>The extension the last completion asked for.</summary>
    public TimeSpan? CompletedFor { get; private set; }

    public IReadOnlyDictionary<string, IdempotencyEntry> Entries =>
        _entries.ToDictionary(pair => pair.Key, pair => pair.Value.Entry);

    public Task<string?> TryClaimAsync(string key, TimeSpan lease, CancellationToken ct)
    {
        Calls.Add($"claim {key}");
        Tokens["claim"] = ct;
        ClaimedFor = lease;

        string token = Guid.CreateVersion7().ToString("N");
        bool claimed = _entries.TryAdd(key, new Held(token, new IdempotencyEntry(true, null)));

        if (claimed)
            MintedToken = token;

        return Task.FromResult(claimed ? token : null);
    }

    public Task<IdempotencyEntry?> GetAsync(string key, CancellationToken ct)
    {
        Calls.Add($"get {key}");
        Tokens["get"] = ct;
        return Task.FromResult(_entries.TryGetValue(key, out Held? held) ? held.Entry : null);
    }

    public Task CompleteAsync(string key, string claim, string payload, TimeSpan afterLease, CancellationToken ct)
    {
        Calls.Add($"complete {key}");
        Tokens["complete"] = ct;
        WrittenUnder = claim;
        CompletedFor = afterLease;

        if (CompleteFault is not null)
            return Task.FromException(CompleteFault);

        if (Owns(key, claim))
            _entries[key] = new Held(claim, new IdempotencyEntry(false, payload));

        return Task.CompletedTask;
    }

    public Task ReleaseAsync(string key, string claim, CancellationToken ct)
    {
        Calls.Add($"release {key}");
        Tokens["release"] = ct;
        WrittenUnder = claim;

        if (Owns(key, claim))
            _entries.TryRemove(key, out _);

        return Task.CompletedTask;
    }

    public Task<IReadOnlyCollection<string>> UnheldAsync(
        IReadOnlyCollection<string> keys,
        CancellationToken ct)
    {
        Calls.Add($"unheld {keys.Count}");
        Tokens["unheld"] = ct;

        IReadOnlyCollection<string> unheld = [.. keys.Where(key => !_entries.ContainsKey(key))];

        return Task.FromResult(unheld);
    }

    /// <summary>Plants a completed entry, standing in for an earlier attempt that committed.</summary>
    public void Completed(string key, string payload) =>
        _entries[key] = new Held(Planted, new IdempotencyEntry(false, payload));

    /// <summary>Plants a claim nobody finished — the in-flight case.</summary>
    public void InFlight(string key) =>
        _entries[key] = new Held(Planted, new IdempotencyEntry(true, null));

    /// <summary>A planted entry's token, which no test passes, since the entry belongs to another attempt.</summary>
    private const string Planted = "planted-by-another-attempt";

    private bool Owns(string key, string claim) =>
        _entries.TryGetValue(key, out Held? held) && held.Token == claim;

    private sealed record Held(string Token, IdempotencyEntry Entry);
}

/// <summary>A caller, with a factory per case §8.5's subject segment distinguishes.</summary>
internal sealed class StubCurrentUser : ICurrentUser
{
    private readonly Guid? _id;

    private StubCurrentUser(Guid? id, bool isAuthenticated)
    {
        _id = id;
        IsAuthenticated = isAuthenticated;
    }

    public bool IsAuthenticated { get; }

    public Guid Id => _id ?? throw new InvalidOperationException("No subject that is a GUID.");

    public bool TryGetId(out Guid id)
    {
        id = _id ?? Guid.Empty;
        return _id is not null;
    }

    public static StubCurrentUser Authenticated(Guid id) => new(id, isAuthenticated: true);

    /// <summary>A signed-in caller whose subject is not a GUID, so <see cref="Id"/> throws (§11.4).</summary>
    public static StubCurrentUser WithoutGuidSubject() => new(null, isAuthenticated: true);

    /// <summary>No caller: an anonymous HTTP request or a message-borne command alike (§8.5).</summary>
    public static StubCurrentUser Anonymous() => new(null, isAuthenticated: false);

    public bool HasPermission(string permission) => false;
}
