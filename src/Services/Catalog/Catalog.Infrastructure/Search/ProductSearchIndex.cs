using Catalog.Application.Products.GetProducts;

namespace Catalog.Infrastructure.Search;

/// <summary>
/// ADR-306's index: each word of every listed product's names, in <see cref="SearchText"/>'s spelling, with the
/// products that hold it and each product's listing keys (ADR-309). A search matches a product when each of its words
/// begins one of the product's words, to within <see cref="Typos"/> edits, in any of the search's readings.
/// </summary>
public sealed class ProductSearchIndex : IDisposable
{
    private readonly Dictionary<string, HashSet<Guid>> _products = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, (string[] Words, ProductMatch Product)> _held = [];
    private readonly ReaderWriterLockSlim _lock = new();

    /// <summary>
    /// The words of a reading a search matches, the rest left unread: each word scans every word the index holds,
    /// so an anonymous caller's long search would otherwise cost that scan once per word (ADR-306).
    /// </summary>
    public const int MaxWords = 8;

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
    /// Replaces each product's words and keys with its names' words and its own, or removes a product the listing
    /// hides.
    /// </summary>
    public void Apply(IEnumerable<ProductNames> changes)
    {
        // Spelled before the lock is taken, so a search waits only for the dictionaries' own writes.
        List<(ProductMatch Product, string[]? Words)> spelled =
        [
            .. changes.Select(c =>
                (c.Product, c.Listed ? c.Names.SelectMany(SearchText.Words).Distinct().ToArray() : null))
        ];

        _lock.EnterWriteLock();
        try
        {
            foreach ((ProductMatch product, string[]? words) in spelled)
            {
                Guid id = product.Id;
                if (_held.Remove(id, out (string[] Words, ProductMatch Product) held))
                {
                    foreach (string word in held.Words)
                        Unlink(word, id);
                }

                if (words is null)
                    continue;

                _held[id] = (words, product);
                foreach (string word in words)
                {
                    if (!_products.TryGetValue(word, out HashSet<Guid>? ids))
                        _products[word] = ids = [];
                    ids.Add(id);
                }
            }
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <summary>The products the search matches in any of its readings; empty where it has no word.</summary>
    /// <remarks>The token is read before each word's scan, so the request's deadline stops it (ADR-309).</remarks>
    public IReadOnlyCollection<ProductMatch> Find(string search, CancellationToken ct = default)
    {
        IReadOnlyList<IReadOnlyList<string>> readings = SearchText.Readings(search);
        HashSet<Guid> found = [];

        _lock.EnterReadLock();
        try
        {
            foreach (IReadOnlyList<string> reading in readings)
            {
                HashSet<Guid>? matched = null;
                foreach (string word in reading.Distinct().Take(MaxWords))
                {
                    ct.ThrowIfCancellationRequested();
                    HashSet<Guid> any = [];
                    foreach ((string held, HashSet<Guid> ids) in _products)
                    {
                        if (Begins(word, held))
                            any.UnionWith(ids);
                    }

                    if (matched is null)
                        matched = any;
                    else
                        matched.IntersectWith(any);

                    if (matched.Count == 0)
                        break;
                }

                found.UnionWith(matched ?? []);
            }

            return [.. found.Select(id => _held[id].Product)];
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    public void Dispose() => _lock.Dispose();

    /// <summary>
    /// Whether <paramref name="word"/> is within its <see cref="Typos"/> of a prefix of <paramref name="held"/>,
    /// counting an insertion, a deletion, a substitution and two neighbours swapped as one edit each.
    /// </summary>
    public static bool Begins(string word, string held)
    {
        int typos = Typos(word);
        if (typos == 0)
            return held.StartsWith(word, StringComparison.Ordinal);
        if (held.Length < word.Length - typos)
            return false;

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

        for (int i = 1; i <= word.Length; i++)
        {
            current[0] = i;
            for (int j = 1; j < columns; j++)
            {
                int cost = word[i - 1] == held[j - 1] ? 0 : 1;
                int distance = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1), previous[j - 1] + cost);
                if (i > 1 && j > 1 && word[i - 1] == held[j - 2] && word[i - 2] == held[j - 1])
                    distance = Math.Min(distance, before[j - 2] + 1);
                current[j] = distance;
            }

            Span<int> spent = before;
            before = previous;
            previous = current;
            current = spent;
        }

        foreach (int distance in previous)
        {
            if (distance <= typos)
                return true;
        }

        return false;
    }

    private void Unlink(string word, Guid id)
    {
        if (_products.TryGetValue(word, out HashSet<Guid>? ids) && ids.Remove(id) && ids.Count == 0)
            _products.Remove(word);
    }
}
