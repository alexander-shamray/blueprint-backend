using Catalog.Domain.Categories;
using Common.Domain;
using Shouldly;
using Xunit;

namespace Catalog.Domain.Tests;

/// <summary>ADR-298's tree, tested §12.3's way: no dependencies and no doubles.</summary>
public class CategoryTests
{
    [Fact]
    public void A_root_has_no_parent_and_a_child_is_one_level_under_its_parent()
    {
        var root = Category.Create("Lighting", null);
        var child = Category.Create("Desk lamps", root);

        root.Id.Value.ShouldNotBe(Guid.Empty);
        root.Parent.ShouldBeNull();
        root.Depth.ShouldBe(0);
        child.Name.ShouldBe("Desk lamps");
        child.Parent.ShouldBe(root.Id);
        child.Depth.ShouldBe(1);
        child.DomainEvents.ShouldBeEmpty("nothing outside Catalog reads the tree");
    }

    [Fact]
    public void The_deepest_level_takes_no_child()
    {
        Category node = Category.Create("Level 1", null);
        for (int level = 2; level <= Category.MaxLevels; level++)
            node = Category.Create($"Level {level}", node);

        node.Depth.ShouldBe(Category.MaxLevels - 1);
        Should.Throw<DomainException>(() => Category.Create("Too deep", node));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void An_empty_name_is_a_bug_the_aggregate_refuses(string name)
    {
        Should.Throw<DomainException>(() => Category.Create(name, null));
    }

    [Fact]
    public void A_name_past_its_bound_is_a_bug_the_aggregate_refuses()
    {
        Category.Create(new string('c', Category.MaxNameLength), null).Name.Length.ShouldBe(Category.MaxNameLength);
        Should.Throw<DomainException>(() => Category.Create(new string('c', Category.MaxNameLength + 1), null));
    }

    [Fact]
    public void Localising_replaces_the_names_whole_and_a_locale_that_stays_keeps_its_row()
    {
        var category = Category.Create("Lighting", null);
        category.Localise([new CategoryLocalisation("de", "Licht"), new CategoryLocalisation("fr", "Luminaires")]);
        CategoryLocalisation german = category.Localisations.Single(l => l.Locale == "de");

        category.Localise([new CategoryLocalisation("de", "Beleuchtung"), new CategoryLocalisation("pl", "Lampy")]);

        category.Localisations.Select(l => (l.Locale, l.Name)).ShouldBe([("de", "Beleuchtung"), ("pl", "Lampy")]);
        category.Localisations.ShouldContain(german);
        category.Name.ShouldBe("Lighting");
        category.DomainEvents.ShouldBeEmpty("nothing outside Catalog reads the tree");
    }

    [Fact]
    public void Two_names_for_one_locale_and_too_many_are_bugs_the_aggregate_refuses()
    {
        var category = Category.Create("Lighting", null);

        Should.Throw<DomainException>(() => category.Localise(
            [new CategoryLocalisation("de-DE", "Licht"), new CategoryLocalisation("DE-de", "Lampen")]));
        Should.Throw<DomainException>(() => category.Localise(
            [
                .. Enumerable.Range(0, Category.MaxLocalisations + 1)
                    .Select(n => new CategoryLocalisation($"l{n}", "Licht"))
            ]));
        category.Localisations.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("", 1)]
    [InlineData("de", 0)]
    [InlineData("de", Category.MaxNameLength + 1)]
    public void A_localisation_with_no_locale_or_a_name_out_of_bounds_is_a_bug_it_refuses(string locale, int length)
    {
        Should.Throw<DomainException>(() => new CategoryLocalisation(locale, new string('c', length)));
    }
}
