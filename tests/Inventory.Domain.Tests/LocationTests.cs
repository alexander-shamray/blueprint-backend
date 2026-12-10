using Common.Domain;
using Inventory.Domain.Locations;
using Shouldly;
using Xunit;

namespace Inventory.Domain.Tests;

public class LocationTests
{
    [Fact]
    public void A_created_location_is_disabled_and_raises_nothing()
    {
        Location location = Location.Create("WH-NORTH", "North", 3);

        location.Code.ShouldBe("WH-NORTH");
        location.Name.ShouldBe("North");
        location.Rank.ShouldBe(3);
        location.Enabled.ShouldBeFalse("stock is still one pool, so a new location must count for nothing (ADR-316)");
        location.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void Rename_and_rerank_keep_the_code()
    {
        Location location = Location.Create("WH-NORTH", "North", 3);

        location.Rename("North warehouse");
        location.Rerank(0);

        location.Name.ShouldBe("North warehouse");
        location.Rank.ShouldBe(0);
        location.Code.ShouldBe("WH-NORTH");
    }

    [Theory]
    [InlineData("", "North", 0)]
    [InlineData("WH", " ", 0)]
    [InlineData("WH", "North", -1)]
    public void An_empty_code_or_name_or_a_negative_rank_is_a_bug_guard(string code, string name, int rank)
    {
        Should.Throw<DomainException>(() => Location.Create(code, name, rank));
    }

    [Fact]
    public void A_code_or_name_past_its_bound_is_a_bug_guard()
    {
        Should.Throw<DomainException>(() => Location.Create(new string('c', Location.MaxCodeLength + 1), "N", 0));
        Should.Throw<DomainException>(() => Location.Create("WH", new string('n', Location.MaxNameLength + 1), 0));

        Location location = Location.Create(new string('c', Location.MaxCodeLength), "N", 0);
        Should.Throw<DomainException>(() => location.Rename(new string('n', Location.MaxNameLength + 1)));
        Should.Throw<DomainException>(() => location.Rerank(-1));
    }
}
