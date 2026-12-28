using System.Text;
using Catalog.Application.Products.GetProducts;
using Catalog.Infrastructure.Search;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace Catalog.Application.Tests;

/// <summary>
/// ADR-306's matching: a typo, the other keyboard layout and the other script each find a product; and ADR-312's
/// corrected query and suggestions; and ADR-386's name or search no speller could read.
/// </summary>
public sealed class ProductSearchIndexTests : IDisposable
{
    private readonly SkipLog _log = new();
    private readonly ProductSearchIndex _index;

    public ProductSearchIndexTests() => _index = new ProductSearchIndex(_log);

    public void Dispose() => _index.Dispose();

    private Guid Add(params string[] names)
    {
        Guid id = Guid.CreateVersion7();
        _index.Apply([new ProductNames(Keys(id, names[0]), true, names)]);
        return id;
    }

    private static ProductMatch Keys(Guid id, string name) => new(id, name, DateTimeOffset.UnixEpoch, null);

    private Guid[] Find(string search) =>
        [.. _index.Find(search, TestContext.Current.CancellationToken).Matches.Select(p => p.Id)];

    private string? Corrected(string search) =>
        _index.Find(search, TestContext.Current.CancellationToken).CorrectedQuery;

    private IReadOnlyList<string> Suggest(string prefix, int limit = 10) =>
        _index.Suggest(prefix, limit, TestContext.Current.CancellationToken);

    [Theory]
    [InlineData("Walnut desk lamp", "DESK")]
    [InlineData("Walnut desk lamp", "lam")]
    [InlineData("Walnut desk lamp", "lamp walnut")]
    [InlineData("Milk", "mlik")]
    [InlineData("Mozzarella", "mozarela")]
    [InlineData("Chocolate", "chocolatte")]
    [InlineData("Молоко", "vjkjrj")]
    [InlineData("Coffee", "сщаауу")]
    [InlineData("Бублик", "<e,kbr")]
    [InlineData("Южный", ">;ysq")]
    [InlineData("Жёлудь", ":`kelm")]
    [InlineData("Эклер", "\"rkth")]
    [InlineData("Халва", "{fkdf")]
    [InlineData("Молоко", "moloko")]
    [InlineData("Хлеб", "khleb")]
    [InlineData("Yogurt", "йогурт")]
    [InlineData("Моцарелла", "mozzarella")]
    [InlineData("Ёлка", "елка")]
    [InlineData("Pâté", "pate")]
    [InlineData("Straße", "strasse")]
    [InlineData("Milk 500 ml", "500")]
    public void A_search_finds_a_name_whose_words_it_begins_within_its_typos(string name, string search)
    {
        Guid id = Add(name);

        Find(search).ShouldBe([id]);
    }

    [Theory]
    [InlineData("Walnut lamp", "walnut chair")]
    [InlineData("Tea", "tex")]
    [InlineData("Milk 500 ml", "300")]
    [InlineData("Milk", "silk cotton")]
    [InlineData("100% wool", "%")]
    public void A_search_misses_a_name_one_of_its_words_does_not_begin(string name, string search)
    {
        Add(name);

        Find(search).ShouldBeEmpty();
    }

    [Fact]
    public void A_search_finds_a_product_by_any_of_its_names()
    {
        Guid id = Add("Milk", "Молоко", "Lait");

        Find("молоко").ShouldBe([id]);
        Find("lait").ShouldBe([id]);
    }

    [Fact]
    public void A_change_replaces_the_words_and_a_hidden_product_leaves_the_index()
    {
        Guid id = Add("Walnut lamp");

        _index.Apply([new ProductNames(Keys(id, "Brass lamp"), true, ["Brass lamp"])]);
        Find("walnut").ShouldBeEmpty();
        Find("brass").ShouldBe([id]);

        _index.Apply([new ProductNames(Keys(id, "Brass lamp"), false, ["Brass lamp"])]);
        Find("lamp").ShouldBeEmpty();
        _index.Count.ShouldBe(0);
    }

    [Fact]
    public void A_match_carries_the_listing_keys_the_latest_change_gave_it()
    {
        Guid id = Guid.CreateVersion7();
        DateTimeOffset published = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        ProductMatch first = new(id, "Walnut lamp", published, Guid.CreateVersion7());
        ProductMatch moved = first with { Name = "Walnut desk lamp", CategoryId = Guid.CreateVersion7() };

        _index.Apply([new ProductNames(first, true, [first.Name])]);
        _index.Apply([new ProductNames(moved, true, [moved.Name])]);

        // ADR-309: a searched page is ordered and narrowed by these, so a stale key would misplace the product.
        _index.Find("walnut", TestContext.Current.CancellationToken).Matches.ShouldBe([moved]);
    }

    [Fact]
    public void A_search_past_its_deadline_stops_before_scanning_a_word()
    {
        Add("Walnut desk lamp");
        using CancellationTokenSource deadline =
            CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.Cancel();

        // ADR-309: the scan runs in memory, so only the token the request passes in stops it.
        Should.Throw<OperationCanceledException>(() => _index.Find("walnut", deadline.Token));
    }

    [Fact]
    public void A_search_reads_its_first_words_up_to_the_bound_and_leaves_the_rest()
    {
        Guid id = Add("Walnut desk lamp");

        // Eight distinct words that each begin one of the name's, then one that begins none.
        Find("w wa wal waln walnu walnut d de sofa").ShouldBe([id]);
        ProductSearchIndex.MaxWords.ShouldBe(8);
    }

    [Fact]
    public void A_product_holds_its_first_words_up_to_the_bound_taking_one_from_each_name_in_turn()
    {
        string[] own = [.. Enumerable.Range(1000, ProductSearchIndex.MaxHeldWords).Select(i => $"{i}")];

        Guid id = Add(string.Join(' ', own), "Молоко");

        // The localised name's one word is taken in the first turn, so the own name's last is the one left out.
        Find("moloko").ShouldBe([id]);
        Find(own[^2]).ShouldBe([id]);
        Find(own[^1]).ShouldBeEmpty();
    }

    [Fact]
    public void A_word_products_share_is_found_for_each_as_others_come_and_go()
    {
        Guid first = Add("Walnut lamp");
        Guid second = Add("Walnut chair");
        Guid third = Add("Walnut desk");
        Find("walnut").ShouldBe([first, second, third], ignoreOrder: true);

        Hide(first);
        Find("walnut").ShouldBe([second, third], ignoreOrder: true);
        Hide(third);
        Find("walnut").ShouldBe([second]);

        Guid fourth = Add("Walnut shelf");
        Find("walnut").ShouldBe([second, fourth], ignoreOrder: true);
        Hide(second);
        Hide(fourth);
        Find("walnut").ShouldBeEmpty();

        void Hide(Guid id) => _index.Apply([new ProductNames(Keys(id, "Walnut"), false, ["Walnut"])]);
    }

    [Theory]
    [InlineData("lamp", "lamps", true)]
    [InlineData("lmap", "lamps", true)]
    [InlineData("lapm", "lamp", true)]
    [InlineData("lamb", "lamp", true)]
    [InlineData("lab", "lamb", false)]
    [InlineData("lamp", "stamp", false)]
    [InlineData("mozzarela", "mozarela", true)]
    [InlineData("mozzarela", "mzrla", false)]
    public void A_word_begins_a_held_word_within_one_typo_under_eight_letters_and_two_from_there(
        string word,
        string held,
        bool begins)
    {
        ProductSearchIndex.Begins(word, held).ShouldBe(begins);
    }

    [Theory]
    [InlineData("Milk", "mil")]
    [InlineData("Walnut desk lamp", "DESK lamp")]
    [InlineData("Молоко", "moloko")]
    [InlineData("Milk", "tea")]
    public void A_search_answered_as_typed_or_not_at_all_names_no_correction(string name, string search)
    {
        Add(name);

        Corrected(search).ShouldBeNull();
    }

    [Theory]
    [InlineData("Milk", "mlik", "milk")]
    [InlineData("Молоко", "vjkjrj", "молоко")]
    [InlineData("Coffee", "сщаауу", "coffee")]
    [InlineData("Walnut desk lamp", "walnut dsek", "walnut desk")]
    [InlineData("Walnut desk lamp", "Walnt, LAMP", "walnut lamp")]
    [InlineData("Milk", "ь", "m")]
    public void A_search_read_through_a_typo_or_the_other_layout_names_the_query_it_answered(
        string name,
        string search,
        string corrected)
    {
        Add(name);

        Corrected(search).ShouldBe(corrected);
    }

    [Fact]
    public void A_correction_names_the_word_as_most_names_spell_it()
    {
        Add("Молоко");
        Add("Молоко 3,2%");
        Add("Moloko bar");

        // Each folds to one word, and two of three names write it in Cyrillic.
        Corrected("mloko").ShouldBe("молоко");
    }

    [Fact]
    public void A_correction_prefers_the_reading_with_fewer_edits()
    {
        Add("Молоко");
        Add("Vjkjrb");

        // As typed it is one edit from the second; in the other layout, none from the first.
        Corrected("vjkjrj").ShouldBe("молоко");
    }

    [Fact]
    public void Suggestions_put_the_closest_first_then_the_name_ignoring_case_each_once()
    {
        Add("Milk chocolate");
        Add("milk");
        Add("Milk");
        Add("Mild cheese");
        Add("Silk scarf");

        Suggest("mil").ShouldBe(["Mild cheese", "Milk", "Milk chocolate"]);
    }

    [Fact]
    public void A_suggestion_through_a_typo_follows_every_exact_one()
    {
        Add("Clamp");
        Add("Lamp shade");

        Suggest("lamp").ShouldBe(["Lamp shade", "Clamp"]);
    }

    [Fact]
    public void A_suggestion_is_the_name_a_search_matched_and_not_the_products_others()
    {
        Add("Milk", "Молоко");

        Suggest("моло").ShouldBe(["Молоко"]);
        Suggest("vjkj").ShouldBe(["Молоко"]);
    }

    [Fact]
    public void Suggestions_stop_at_their_limit_and_a_search_with_no_word_suggests_nothing()
    {
        Add("Milk");
        Add("Milk chocolate");
        Add("Milkshake");

        Suggest("milk", 2).ShouldBe(["Milk", "Milk chocolate"]);
        Suggest("%").ShouldBeEmpty();
    }

    [Fact]
    public void A_word_s_distance_is_its_fewest_edits_to_a_prefix_within_its_typos()
    {
        ProductSearchIndex.Distance("lamp", "lamps").ShouldBe(0);
        ProductSearchIndex.Distance("lmap", "lamps").ShouldBe(1);
        ProductSearchIndex.Distance("chocolatte", "chocolate").ShouldBe(1);
        ProductSearchIndex.Distance("lamp", "stamp").ShouldBeNull();

        // Edits early in the word, and a swap at its end, which a scan stopped too soon would miss.
        ProductSearchIndex.Distance("zzchocolate", "chocolate").ShouldBe(2);
        ProductSearchIndex.Distance("hcocolaet", "chocolate").ShouldBe(2);
    }

    [Fact]
    public void A_code_point_that_cannot_be_normalised_separates_words_in_a_name_and_in_a_search()
    {
        // Built here, as theory data would carry a lone half through serialisation as U+FFFD.
        foreach (char broken in new[] { '\uFFFE', '\uD83C', '\uDF33' })
        {
            Guid id = Add("Walnut" + broken + "lamp" + broken);

            Find("lamp" + broken + "walnut").ShouldContain(id);
            Suggest("wal" + broken).ShouldContain("Walnut" + broken + "lamp" + broken);
            Find(broken.ToString()).ShouldBeEmpty();
        }

        _log.Entries.ShouldBeEmpty();
    }

    [Fact]
    public void Every_code_point_can_be_spelled()
    {
        // A pair is read whole, so the letters around it stay words of their own.
        SearchText.Words("milk" + char.ConvertFromUtf32(0x1F95B) + "tea").ShouldBe(["milk", "tea"]);

        StringBuilder every = new();
        for (int c = 0; c <= char.MaxValue; c++)
            every.Append((char)c).Append(' ');
        for (int c = char.MaxValue + 1; c <= 0x10FFFF; c++)
            every.Append(char.ConvertFromUtf32(c));

        SearchText.Words(every.ToString()).ShouldNotBeEmpty();
    }

    [Fact]
    public void A_product_that_cannot_be_spelled_is_skipped_and_logged_and_the_rest_of_its_delta_is_applied()
    {
        Guid broken = Add("Milk");
        Guid before = Guid.CreateVersion7();
        Guid after = Guid.CreateVersion7();

        // The speller reads every code point, so a name that is missing stands in for one it cannot read.
        _index.Apply(
        [
            new ProductNames(Keys(before, "Lamp"), true, ["Lamp"]),
            new ProductNames(Keys(broken, "Milk"), true, ["Milk", null!]),
            new ProductNames(Keys(after, "Lamp shade"), true, ["Lamp shade"])
        ]);

        Find("lamp").ShouldBe([before, after], ignoreOrder: true);
        Find("milk").ShouldBeEmpty();
        (LogLevel level, string message) = _log.Entries.ShouldHaveSingleItem();
        level.ShouldBe(LogLevel.Warning);
        message.ShouldContain(broken.ToString());
    }

    private sealed class SkipLog : ILogger<ProductSearchIndex>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }
}
