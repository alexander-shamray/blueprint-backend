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
}
