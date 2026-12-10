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
        _index.Apply([new ProductNames(id, true, names)]);
        return id;
    }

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

        _index.Find(search).ShouldBe([id]);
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

        _index.Find(search).ShouldBeEmpty();
    }

    [Fact]
    public void A_search_finds_a_product_by_any_of_its_names()
    {
        Guid id = Add("Milk", "Молоко", "Lait");

        _index.Find("молоко").ShouldBe([id]);
        _index.Find("lait").ShouldBe([id]);
    }

    [Fact]
    public void A_change_replaces_the_words_and_a_hidden_product_leaves_the_index()
    {
        Guid id = Add("Walnut lamp");

        _index.Apply([new ProductNames(id, true, ["Brass lamp"])]);
        _index.Find("walnut").ShouldBeEmpty();
        _index.Find("brass").ShouldBe([id]);

        _index.Apply([new ProductNames(id, false, ["Brass lamp"])]);
        _index.Find("lamp").ShouldBeEmpty();
        _index.Count.ShouldBe(0);
    }

    [Fact]
    public void A_search_reads_its_first_words_up_to_the_bound_and_leaves_the_rest()
    {
        Guid id = Add("Walnut desk lamp");

        // Eight distinct words that each begin one of the name's, then one that begins none.
        _index.Find("w wa wal waln walnu walnut d de sofa").ShouldBe([id]);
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
