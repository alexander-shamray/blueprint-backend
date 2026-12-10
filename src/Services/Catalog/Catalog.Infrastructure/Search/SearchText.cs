using System.Globalization;
using System.Text;

namespace Catalog.Infrastructure.Search;

/// <summary>
/// ADR-306's one spelling of a name and of a search: lower case, no diacritic, Cyrillic transliterated to Latin and
/// the spellings a transliteration varies between folded together, so "Молоко", "moloko" and "Mołoko" are one word.
/// </summary>
public static class SearchText
{
    // The two layouts' keys in the same order, so a character's index in one is its key's in the other.
    private const string Qwerty = "`qwertyuiop[]asdfghjkl;'zxcvbnm,.";
    private const string Jcuken = "ёйцукенгшщзхъфывапролджэячсмитьбю";

    // After the diacritics are stripped, so ё arrives as е and й as и; ь and ъ are written as nothing.
    private static readonly Dictionary<char, string> Cyrillic = new()
    {
        ['а'] = "a",
        ['б'] = "b",
        ['в'] = "v",
        ['г'] = "g",
        ['ґ'] = "g",
        ['д'] = "d",
        ['е'] = "e",
        ['є'] = "ie",
        ['ж'] = "zh",
        ['з'] = "z",
        ['и'] = "i",
        ['і'] = "i",
        ['к'] = "k",
        ['л'] = "l",
        ['м'] = "m",
        ['н'] = "n",
        ['о'] = "o",
        ['п'] = "p",
        ['р'] = "r",
        ['с'] = "s",
        ['т'] = "t",
        ['у'] = "u",
        ['ў'] = "u",
        ['ф'] = "f",
        ['х'] = "h",
        ['ц'] = "ts",
        ['ч'] = "ch",
        ['ш'] = "sh",
        ['щ'] = "sch",
        ['ъ'] = "",
        ['ы'] = "i",
        ['ь'] = "",
        ['э'] = "e",
        ['ю'] = "iu",
        ['я'] = "ia"
    };

    // Latin letters a canonical decomposition leaves whole.
    private static readonly Dictionary<char, string> Ligatures = new()
    {
        ['ß'] = "ss",
        ['æ'] = "ae",
        ['œ'] = "oe",
        ['ø'] = "o",
        ['ł'] = "l",
        ['đ'] = "d",
        ['þ'] = "th"
    };

    /// <summary>The words of a name, each in the one spelling, in the order the name has them.</summary>
    public static IReadOnlyList<string> Words(string text)
    {
        StringBuilder folded = new(text.Length);
        foreach (char c in text.ToLowerInvariant().Normalize(NormalizationForm.FormKD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;

            if (Cyrillic.TryGetValue(c, out string? latin) || Ligatures.TryGetValue(c, out latin))
                folded.Append(latin);
            else
                folded.Append(char.IsLetterOrDigit(c) ? c : ' ');
        }

        return
        [
            .. folded
                .ToString()
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(Phonetic)
        ];
    }

    /// <summary>
    /// The words of a search as typed, and as the same keys would have typed them in the other layout, each reading
    /// distinct; a reading with no word in it is left out.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<string>> Readings(string search)
    {
        string typed = search.ToLowerInvariant();
        List<IReadOnlyList<string>> readings = [];

        Add(typed);
        if (typed.Any(c => c is >= 'a' and <= 'z'))
            Add(Swap(typed, Qwerty, Jcuken));
        if (typed.Any(c => Jcuken.Contains(c, StringComparison.Ordinal)))
            Add(Swap(typed, Jcuken, Qwerty));

        return readings;

        void Add(string text)
        {
            IReadOnlyList<string> words = Words(text);
            if (words.Count > 0 && !readings.Any(r => r.SequenceEqual(words)))
                readings.Add(words);
        }
    }

    private static string Swap(string text, string from, string to) =>
        string.Create(
            text.Length,
            (text, from, to),
            static (span, state) =>
            {
                for (int i = 0; i < span.Length; i++)
                {
                    char c = state.text[i];
                    int key = state.from.IndexOf(c, StringComparison.Ordinal);
                    span[i] = key < 0 ? c : state.to[key];
                }
            });

    // The spellings Latin and a transliteration vary between, folded to one: kh and h, ph and f, c and k (but ch), q
    // and k, w and v, x and ks, y, j and i; then a doubled letter as one.
    private static string Phonetic(string word)
    {
        StringBuilder folded = new(word.Length);
        for (int i = 0; i < word.Length; i++)
        {
            char c = word[i];
            char next = i + 1 < word.Length ? word[i + 1] : '\0';
            string spelling = (c, next) switch
            {
                ('k', 'h') => "",
                ('p', 'h') => "",
                ('h', _) when i > 0 && word[i - 1] == 'p' => "f",
                ('c', 'h') => "c",
                ('c', _) or ('q', _) => "k",
                ('w', _) => "v",
                ('x', _) => "ks",
                ('y', _) or ('j', _) => "i",
                _ => c.ToString()
            };

            foreach (char s in spelling)
            {
                if (folded.Length == 0 || folded[^1] != s || char.IsDigit(s))
                    folded.Append(s);
            }
        }

        return folded.ToString();
    }
}
