using FluentValidation.TestHelper;
using Inventory.Application.Locations.CreateLocation;
using Inventory.Application.Locations.RenameLocation;
using Inventory.Application.Locations.RerankLocation;
using Inventory.Domain.Locations;
using Xunit;

namespace Inventory.Application.Tests;

public class LocationValidatorTests
{
    private readonly CreateLocationValidator _create = new();
    private readonly RenameLocationValidator _rename = new();
    private readonly RerankLocationValidator _rerank = new();

    [Fact]
    public void A_whole_creation_passes()
    {
        _create
            .TestValidate(new CreateLocationCommand(Guid.CreateVersion7(), "WH-NORTH", "North", 0))
            .ShouldNotHaveAnyValidationErrors();
    }

    [Theory]
    [InlineData("")]
    [InlineData(" WH")]
    [InlineData("WH ")]
    [InlineData("WH\u0001")]
    public void A_code_that_is_empty_padded_or_invisible_is_refused(string code)
    {
        _create
            .TestValidate(new CreateLocationCommand(Guid.CreateVersion7(), code, "North", 0))
            .ShouldHaveValidationErrorFor(c => c.Code);
    }

    [Fact]
    public void A_code_past_its_bound_is_refused()
    {
        _create
            .TestValidate(
                new CreateLocationCommand(
                    Guid.CreateVersion7(),
                    new string('c', Location.MaxCodeLength + 1),
                    "North",
                    0))
            .ShouldHaveValidationErrorFor(c => c.Code);
    }

    [Fact]
    public void An_omitted_or_negative_rank_and_an_empty_command_id_are_refused()
    {
        _create
            .TestValidate(new CreateLocationCommand(Guid.CreateVersion7(), "WH", "North", null))
            .ShouldHaveValidationErrorFor(c => c.Rank);
        _create
            .TestValidate(new CreateLocationCommand(Guid.Empty, "WH", "North", 0))
            .ShouldHaveValidationErrorFor(c => c.CommandId);
        _rerank
            .TestValidate(new RerankLocationCommand(Guid.CreateVersion7(), -1))
            .ShouldHaveValidationErrorFor(c => c.Rank);
        _rerank
            .TestValidate(new RerankLocationCommand(Guid.CreateVersion7(), null))
            .ShouldHaveValidationErrorFor(c => c.Rank);
    }

    [Theory]
    [InlineData("")]
    [InlineData("North\nSouth")]
    public void A_name_that_is_empty_or_holds_a_line_break_is_refused(string name)
    {
        _rename
            .TestValidate(new RenameLocationCommand(Guid.CreateVersion7(), name))
            .ShouldHaveValidationErrorFor(c => c.Name);
    }

    [Fact]
    public void A_rename_and_a_rerank_of_no_location_are_refused()
    {
        _rename
            .TestValidate(new RenameLocationCommand(Guid.Empty, "North"))
            .ShouldHaveValidationErrorFor(c => c.LocationId);
        _rerank
            .TestValidate(new RerankLocationCommand(Guid.Empty, 0))
            .ShouldHaveValidationErrorFor(c => c.LocationId);
    }
}
