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
        location.Enabled.ShouldBeFalse("a new location holds nothing, so it counts for nothing (ADR-317)");
        location.StockSource.ShouldBe(StockSource.Local);
        location.StockAsOf.ShouldBeNull();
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

    [Fact]
    public void A_local_location_may_be_enabled_whatever_its_confirmation()
    {
        Location location = Location.Create("WH-NORTH", "North", 3);

        location.MayEnable(DateTimeOffset.UtcNow).ShouldBeTrue();
    }

    [Fact]
    public void An_external_location_never_confirmed_may_not_be_enabled()
    {
        Location location = Location.Create("WH-NORTH", "North", 3);
        location.ChangeStockSource(StockSource.External);

        location.MayEnable(DateTimeOffset.UtcNow)
            .ShouldBeFalse("its figures have not been confirmed by anybody (ADR-321)");
    }

    [Fact]
    public void A_change_of_source_clears_the_confirmation_and_a_repeat_changes_nothing()
    {
        Location location = Location.Create("WH-NORTH", "North", 3);

        location.ChangeStockSource(StockSource.External);
        location.ChangeStockSource(StockSource.External);

        location.StockSource.ShouldBe(StockSource.External);
        location.StockAsOf.ShouldBeNull();
        location.DomainEvents.ShouldBeEmpty();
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
