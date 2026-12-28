using Catalog.Application.Products.GetProducts;
using Microsoft.Extensions.Logging;

namespace Catalog.Infrastructure.Search;

/// <summary>
/// ADR-306's index: the products that hold each word, up to <see cref="MaxHeldWords"/> of a product's, and their
/// listing keys (ADR-309). A search matches a product when each of its words begins one of the product's, to within
/// <see cref="Typos"/> edits, in any of the search's readings.
/// </summary>
public sealed class ProductSearchIndex(ILogger<ProductSearchIndex> log) : IDisposable
{
    // Compiled once, for CA1848 (ADR-019). By id alone, since the name is what could not be read.
    private static readonly Action<ILogger, Guid, Exception?> Skipped =
        LoggerMessage.Define<Guid>(
            LogLevel.Warning,
            new EventId(1, nameof(Skipped)),
            "Product {ProductId} has a name the search cannot spell, so no search finds it.");

    private readonly Dictionary<string, Holders> _products = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, Held> _held = [];
    private readonly ReaderWriterLockSlim _lock = new();

    // Fewer edits first, then the name ignoring case, then as written, so the order is the same on every replica.
    private static readonly Comparer<(int Distance, string Name)> Closest =
        Comparer<(int Distance, string Name)>.Create((x, y) => x.Distance != y.Distance
            ? x.Distance.CompareTo(y.Distance)
            : StringComparer.OrdinalIgnoreCase.Compare(x.Name, y.Name) is var name and not 0
                ? name
                : string.CompareOrdinal(x.Name, y.Name));

    /// <summary>
    /// The words of a reading a search matches, the rest left unread: each word scans every word the index holds,
    /// so an anonymous caller's long search would otherwise cost that scan once per word (ADR-306).
    /// </summary>
    public const int MaxWords = 8;

    /// <summary>
    /// The words the index holds of one product, across its names, the rest left out: what bounds a product's share
    /// of each replica's memory and of each search's scan (ADR-392).
    /// </summary>
    public const int MaxHeldWords = 64;

    /// <summary>How many products the index holds.</summary>
    public int Count
    {
        get
        {
            _lock.EnterReadLock();
            try
            {
                return _held.Count;
            }
            finally
            {
                _lock.ExitReadLock();
            }
        }
    }

    /// <summary>
    /// The edits a word of a search may be from one it matches: none under four letters, where one edit makes another
    /// word, nor with a digit, where it makes another number; one under eight letters, and two from there.
    /// </summary>
    public static int Typos(string word) =>
        word.Any(char.IsDigit) ? 0 : word.Length switch { < 4 => 0, < 8 => 1, _ => 2 };

    /// <summary>
    /// Replaces each product's words and keys with its names' words and its own, or removes one the search does
    /// not find. One whose names cannot be spelled is logged and removed too, and never fails the rest (ADR-386).
    /// </summary>
    public void Apply(IEnumerable<ProductNames> changes)
    {
        // Spelled before the lock is taken, so a search waits only for the dictionaries' own writes.
        List<(Guid Id, Held? Held)> spelled =
            [.. changes.Select(c => (c.Product.Id, c.Searchable ? TrySpell(c) : null))];

        // A writer waiting for one slow search holds back every search after it, so a read of nothing takes no lock.
        if (spelled.Count == 0)
            return;

        _lock.EnterWriteLock();
        try
        {
            foreach ((Guid id, Held? spelling) in spelled)
            {
                if (_held.Remove(id, out Held? held))
                {
                    foreach (string word in held.Words)
                        Unlink(word, id);
                }

                if (spelling is null)
                    continue;

                _held[id] = spelling;
                foreach (string word in spelling.Words)
                {
                    _products[word] = _products.TryGetValue(word, out Holders holders)
                        ? holders.With(id)
                        : new Holders(id, null);
                }
            }
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// The products the search matches in any of its readings, empty where it has no word, and the reading it answered
    /// where that is not the search as typed: the closest that matched, a word as typed where it took no edit.
    /// </summary>
    /// <remarks>The token is read before each word's scan, so the request's deadline stops it (ADR-309).</remarks>
    public ProductSearchResult Find(string search, CancellationToken ct = default)
    {
        HashSet<Guid> found = [];
        (int Distance, string Query)? corrected = null;
        bool asTyped = false;

        // Readings leaves out a reading with no word, so where what was typed has none the first is the other layout's.
        bool typedFirst = SearchText.Spell(search).Count > 0;

        _lock.EnterReadLock();
        try
        {
            IReadOnlyList<IReadOnlyList<SpelledWord>> readings = SearchText.Readings(search);
            for (int i = 0; i < readings.Count; i++)
            {
                Reading reading = Match(readings[i], ct);
                if (reading.Matched.Count == 0)
                    continue;

                found.UnionWith(reading.Matched);
                (int distance, string query) = Answered(reading);
                asTyped |= typedFirst && i == 0 && distance == 0;
                if (corrected is null || distance < corrected.Value.Distance)
                    corrected = (distance, query);
            }

            return new ProductSearchResult(
                [.. found.Select(id => _held[id].Product)],
                asTyped ? null : corrected?.Query);
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <summary>
    /// The names of the products the search matches, each name only where every word of a reading begins one of its
    /// own words, ordered by the edits that takes, then by the name ignoring case; one per name whatever its case.
    /// </summary>
    /// <remarks>The token is read before each word's scan and each product's names (ADR-309).</remarks>
    public IReadOnlyList<string> Suggest(string prefix, int limit, CancellationToken ct = default)
    {
        Dictionary<string, (int Distance, string Name)> names = new(StringComparer.OrdinalIgnoreCase);

        _lock.EnterReadLock();
        try
        {
            foreach (IReadOnlyList<SpelledWord> spelled in SearchText.Readings(prefix))
            {
                Reading reading = Match(spelled, ct);
                foreach (Guid id in reading.Matched)
                {
                    ct.ThrowIfCancellationRequested();
                    foreach ((string name, SpelledWord[] words) in _held[id].Names)
                    {
                        if (Edits(reading, words) is not { } distance)
                            continue;

                        (int Distance, string Name) candidate = (distance, name);
                        if (!names.TryGetValue(name, out (int Distance, string Name) kept) ||
                            Closest.Compare(candidate, kept) < 0)
                        {
                            names[name] = candidate;
                        }
                    }
                }
            }
        }
        finally
        {
            _lock.ExitReadLock();
        }

        return [.. names.Values.Order(Closest).Take(limit).Select(n => n.Name)];
    }

    public void Dispose() => _lock.Dispose();

    /// <summary>
    /// Whether <paramref name="word"/> is within its <see cref="Typos"/> of a prefix of <paramref name="held"/>,
    /// counting an insertion, a deletion, a substitution and two neighbours swapped as one edit each.
    /// </summary>
    public static bool Begins(string word, string held) => Distance(word, held) is not null;

    /// <summary>
    /// The fewest edits from <paramref name="word"/> to a prefix of <paramref name="held"/>, as <see cref="Begins"/>
    /// counts them, or null where that is more than the word's <see cref="Typos"/>.
    /// </summary>
    public static int? Distance(string word, string held)
    {
        int typos = Typos(word);
        if (typos == 0)
            return held.StartsWith(word, StringComparison.Ordinal) ? 0 : null;
        if (held.Length < word.Length - typos)
            return null;

        // The optimal-string-alignment distance from the word to each prefix of the held word no longer than the
        // word and its typos, by rows of the word; the last row's least is the closest prefix's.
        // On the stack, since a search runs this once per word the index holds; a word is at most a name long.
        int columns = Math.Min(held.Length, word.Length + typos) + 1;
        Span<int> rows = stackalloc int[columns * 3];
        Span<int> before = rows[..columns];
        Span<int> previous = rows.Slice(columns, columns);
        Span<int> current = rows[(columns * 2)..];
        for (int j = 0; j < columns; j++)
            previous[j] = j;

        int leastBefore = 0;
        for (int i = 1; i <= word.Length; i++)
        {
            current[0] = i;
            int leastHere = i;
            for (int j = 1; j < columns; j++)
            {
                int cost = word[i - 1] == held[j - 1] ? 0 : 1;
                int distance = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1), previous[j - 1] + cost);
                if (i > 1 && j > 1 && word[i - 1] == held[j - 2] && word[i - 2] == held[j - 1])
                    distance = Math.Min(distance, before[j - 2] + 1);
                current[j] = distance;
                leastHere = Math.Min(leastHere, distance);
            }

            // Every later row is reached from these two, so no prefix can come back within the typos.
            if (leastBefore > typos && leastHere > typos)
                return null;
            leastBefore = leastHere;

            Span<int> spent = before;
            before = previous;
            previous = current;
            current = spent;
        }

        int least = int.MaxValue;
        foreach (int distance in previous)
            least = Math.Min(least, distance);

        return least <= typos ? least : null;
    }

    // Each word's closest a name holds, summed, or null where a word begins none of the name's.
    private static int? Edits(Reading reading, SpelledWord[] name)
    {
        int total = 0;
        foreach (Near near in reading.Words)
        {
            int? least = null;
            foreach (SpelledWord word in name)
            {
                if (near.Held.TryGetValue(word.Word, out int distance) && (least is null || distance < least))
                    least = distance;
            }

            if (least is null)
                return null;
            total += least.Value;
        }

        return total;
    }

    private Held? TrySpell(ProductNames change)
    {
        try
        {
            return Spell(change);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Skipped(log, change.Product.Id, ex);
            return null;
        }
    }

    private static Held Spell(ProductNames change)
    {
        (string Name, IReadOnlyList<SpelledWord> Words)[] spelled =
            [.. change.Names.Select(n => (n, SearchText.Spell(n)))];

        // A word from each name in turn, so the bound cuts the ends of the longest names and no locale whole.
        Dictionary<int, int> kept = spelled
            .SelectMany((n, name) => n.Words.Select((_, position) => (Name: name, Position: position)))
            .OrderBy(w => w.Position)
            .Take(MaxHeldWords)
            .CountBy(w => w.Name)
            .ToDictionary();
        (string Name, SpelledWord[] Words)[] names =
            [.. spelled.Select((n, name) => (n.Name, n.Words.Take(kept.GetValueOrDefault(name)).ToArray()))];
        return new Held(change.Product, names, [.. names.SelectMany(n => n.Words).Select(w => w.Word).Distinct()]);
    }

    // Each word of the reading, read as the search reads it, with every held word it begins and the edits that takes.
    private Reading Match(IReadOnlyList<SpelledWord> spelled, CancellationToken ct)
    {
        HashSet<Guid>? matched = null;
        List<Near> words = [];
        foreach (SpelledWord word in spelled.DistinctBy(w => w.Word).Take(MaxWords))
        {
            ct.ThrowIfCancellationRequested();
            HashSet<Guid> any = [];
            Dictionary<string, int> near = new(StringComparer.Ordinal);
            foreach ((string held, Holders holders) in _products)
            {
                if (Distance(word.Word, held) is { } distance)
                {
                    near[held] = distance;
                    holders.AddTo(any);
                }
            }

            words.Add(new Near(word, near));
            if (matched is null)
                matched = any;
            else
                matched.IntersectWith(any);

            if (matched.Count == 0)
                break;
        }

        return new Reading(matched ?? [], words);
    }

    // The reading as it answered: each word as typed where it begins a matched product's word, and otherwise the
    // closest word a matched product holds, the commonest of the ways the names spell it; and the edits, summed.
    private (int Distance, string Query) Answered(Reading reading)
    {
        int total = 0;
        List<string> shown = [];
        foreach (Near near in reading.Words)
        {
            (string Held, int Distance, int Count)? best = null;
            foreach ((string held, int distance) in near.Held)
            {
                Holders holders = _products[held];
                (string, int, int) candidate = (held, distance, holders.Count);
                if (best is { } b && Nearest(candidate, b) >= 0)
                    continue;
                if (holders.Overlaps(reading.Matched))
                    best = candidate;
            }

            // Every matched product holds a word each word of the reading begins, so a best is always found.
            (string bestHeld, int bestDistance, _) = best!.Value;
            total += bestDistance;
            shown.Add(bestDistance == 0 ? near.Word.Shown : Shown(bestHeld));
        }

        return (total, string.Join(' ', shown));
    }

    // Fewest edits, then the word more products hold, then the word itself, so every replica picks alike.
    private static int Nearest((string Held, int Distance, int Count) x, (string Held, int Distance, int Count) y) =>
        x.Distance != y.Distance ? x.Distance.CompareTo(y.Distance)
        : x.Count != y.Count ? y.Count.CompareTo(x.Count)
        : string.CompareOrdinal(x.Held, y.Held);

    // The commonest of the spellings the held products' names give a held word, the least of those tied.
    private string Shown(string held)
    {
        Dictionary<string, int> spellings = new(StringComparer.Ordinal);
        foreach (Guid id in _products[held].Ids)
        {
            foreach ((_, SpelledWord[] words) in _held[id].Names)
            {
                foreach (SpelledWord word in words)
                {
                    if (word.Word == held)
                        spellings[word.Shown] = spellings.GetValueOrDefault(word.Shown) + 1;
                }
            }
        }

        return spellings.OrderByDescending(s => s.Value).ThenBy(s => s.Key, StringComparer.Ordinal).First().Key;
    }

    private void Unlink(string word, Guid id)
    {
        if (!_products.TryGetValue(word, out Holders holders))
            return;
        if (holders.Without(id) is { } left)
            _products[word] = left;
        else
            _products.Remove(word);
    }

    // The products that hold a word: the one alone where there is one, as for most words, since a set for each would
    // be most of the index's memory (ADR-392). Many is null or holds two at least, and One is then unread.
    private readonly record struct Holders(Guid One, HashSet<Guid>? Many)
    {
        public int Count => Many?.Count ?? 1;

        public IEnumerable<Guid> Ids => Many ?? (IEnumerable<Guid>)[One];

        // The set is changed in place, since the index's write lock is held.
        public Holders With(Guid id)
        {
            if (Many is null)
                return id == One ? this : new Holders(default, [One, id]);

            Many.Add(id);
            return this;
        }

        public Holders? Without(Guid id)
        {
            if (Many is null)
                return id == One ? null : this;

            Many.Remove(id);
            return Many.Count == 1 ? new Holders(Many.Single(), null) : this;
        }

        public void AddTo(HashSet<Guid> ids)
        {
            if (Many is null)
                ids.Add(One);
            else
                ids.UnionWith(Many);
        }

        public bool Overlaps(HashSet<Guid> ids) =>
            Many is null ? ids.Contains(One) : Many.Count < ids.Count ? ids.Overlaps(Many) : Many.Overlaps(ids);
    }

    // A listed product's keys, its names each with its held words, and every one across them, which the index links.
    private sealed record Held(ProductMatch Product, (string Name, SpelledWord[] Words)[] Names, string[] Words);

    // A word of a search's reading and each held word it begins, with the edits that takes.
    private sealed record Near(SpelledWord Word, Dictionary<string, int> Held);

    // The products every word of a reading matched, and its words as Match read them.
    private sealed record Reading(HashSet<Guid> Matched, List<Near> Words);
}
