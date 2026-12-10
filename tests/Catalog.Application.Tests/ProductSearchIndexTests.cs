using Catalog.Application.Products.GetProducts;
using Catalog.Infrastructure.Search;
using Shouldly;
using Xunit;

namespace Catalog.Application.Tests;

/// <summary>ADR-306's matching: a typo, the other keyboard layout and the other script each find a product.</summary>
public sealed class ProductSearchIndexTests : IDisposable
{
    private readonly ProductSearchIndex _index = new();

    public void Dispose() => _index.Dispose();

    private Guid Add(params string[] names)
    {
        Guid id = Guid.CreateVersion7();
        _index.Apply([new ProductNames(Keys(id, names[0]), true, names)]);
        return id;
    }

    private static ProductMatch Keys(Guid id, string name) => new(id, name, DateTimeOffset.UnixEpoch, null);

    private Guid[] Find(string search) =>
        [.. _index.Find(search, TestContext.Current.CancellationToken).Select(p => p.Id)];

    [Theory]
    [InlineData("Walnut desk lamp", "DESK")]
    [InlineData("Walnut desk lamp", "lam")]
    [InlineData("Walnut desk lamp", "lamp walnut")]
    [InlineData("Milk", "mlik")]
    [InlineData("Mozzarella", "mozarela")]
    [InlineData("Chocolate", "chocolatte")]
    [InlineData("Молоко", "vjkjrj")]
    [InlineData("Coffee", "сщаауу")]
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
        _index.Find("walnut", TestContext.Current.CancellationToken).ShouldBe([moved]);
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
}
