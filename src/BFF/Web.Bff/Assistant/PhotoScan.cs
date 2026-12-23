using System.Text.Json.Serialization;

namespace Web.Bff.Assistant;

/// <summary>One customer's scan of a fridge, as its frames have built it up: never a photo (ADR-369).</summary>
/// <remarks>
/// <see cref="PhotoScans"/> lets one frame of a customer in at a time, which alone reads and writes what is here.
/// </remarks>
public sealed class PhotoScan
{
    /// <summary>The frames one scan takes, which bounds what a scan can spend.</summary>
    public const int MaxFrames = 40;

    /// <summary>The most products a scan lists, past which only a regular one is added, so none is said to be unseen
    /// that a frame showed.</summary>
    public const int MaxFound = 200;

    /// <summary>The most regular products a scan looks for, the soonest to run out first.</summary>
    public const int MaxRegular = 100;

    private readonly List<FoundProduct> _found = [];

    private readonly HashSet<string> _parts = new(StringComparer.Ordinal);

    public PhotoScan(
        Guid customer,
        string locale,
        RegularPurchasesRead read,
        IReadOnlyList<RegularProduct> regular,
        DateTimeOffset expiresAt)
    {
        Customer = customer;
        Locale = locale;
        Read = read;
        Regular = [.. regular.Take(MaxRegular)];
        ExpiresAt = expiresAt;
    }

    public string Id { get; } = Guid.NewGuid().ToString("N");

    public Guid Customer { get; }

    public string Locale { get; }

    public RegularPurchasesRead Read { get; }

    public IReadOnlyList<RegularProduct> Regular { get; }

    public DateTimeOffset ExpiresAt { get; }

    public IReadOnlyList<FoundProduct> Found => _found;

    /// <summary>The parts of the fridge seen so far, in <see cref="FrameReader.Parts"/>' order.</summary>
    public IReadOnlyList<string> Parts => [.. FrameReader.Parts.Where(_parts.Contains)];

    /// <summary>The frames taken, which <see cref="PhotoScans"/> alone counts, under its lock.</summary>
    public int Frames { get; internal set; }

    /// <summary>Adds what one frame showed; a product already listed, by its id or its name, is not listed again.
    /// </summary>
    public ScanView Add(FrameReport report)
    {
        foreach ((string name, int number) in report.Products)
        {
            // By its place in the list the model was sent, or by its very name where the model gave no such place.
            RegularProduct? regular = number >= 1 && number <= Regular.Count
                ? Regular[number - 1]
                : Regular.FirstOrDefault(r => Same(r.Name, name));

            FoundProduct found = new(regular?.Name ?? name, regular?.ProductId);
            int listed = _found.FindIndex(f => regular is not null && f.ProductId == regular.ProductId);

            if (listed < 0)
                listed = _found.FindIndex(f => Same(f.Name, name) && (regular is null || f.ProductId is null));

            // One listed by name alone gains the id a later frame gives it.
            if (listed >= 0)
                _found[listed] = regular is null ? _found[listed] : found;
            else if (_found.Count < MaxFound || regular is not null)
                _found.Add(found);
        }

        _parts.UnionWith(report.Parts);

        return new ScanView(
            [.. _found],
            [.. Regular.Where(r => _found.All(f => f.ProductId != r.ProductId))],
            Read,
            Parts,
            report.Hint,
            report.Hint == FrameReader.Done,
            MaxFrames - Frames);
    }

    private static bool Same(string name, string other) =>
        string.Equals(name, other, StringComparison.OrdinalIgnoreCase);
}

/// <summary>What became of the read of what the customer buys regularly, when their scan was opened.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RegularPurchasesRead>))]
public enum RegularPurchasesRead
{
    [JsonStringEnumMemberName("read")]
    Read,

    [JsonStringEnumMemberName("switched_off")]
    SwitchedOff,

    [JsonStringEnumMemberName("unavailable")]
    Unavailable
}

/// <summary>A product a scan recognised; the id is there only for one the customer buys regularly.</summary>
public sealed record FoundProduct(string Name, Guid? ProductId);

/// <summary>What one frame's answer holds: the whole scan so far, and what to show the camera next.</summary>
public sealed record ScanView(
    IReadOnlyList<FoundProduct> Found,
    IReadOnlyList<RegularProduct> RegularNotSeen,
    RegularPurchasesRead RegularPurchases,
    IReadOnlyList<string> PartsSeen,
    string Hint,
    bool Complete,
    int FramesLeft);

/// <summary>The model's report of one frame, checked: each product with its number in the regular list, or 0.</summary>
public sealed record FrameReport(
    IReadOnlyList<(string Name, int Regular)> Products,
    IReadOnlyList<string> Parts,
    string Hint);
