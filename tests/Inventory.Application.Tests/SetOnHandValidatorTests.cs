using System.Globalization;
using FluentValidation.TestHelper;
using Inventory.Application.Stock.SetOnHand;
using Xunit;

namespace Inventory.Application.Tests;

public class SetOnHandValidatorTests
{
    private readonly SetOnHandValidator _validator = new();

    [Fact]
    public void A_negative_count_is_refused_before_the_handler()
    {
        _validator
            .TestValidate(new SetOnHandCommand(Guid.CreateVersion7(), -1))
            .ShouldHaveValidationErrorFor(c => c.OnHand);
    }

    [Theory]
    [InlineData("12.5", true)]
    [InlineData("0.001", true)]
    [InlineData("12.5000", true)]
    [InlineData("0.0001", false)]
    [InlineData("12.3456", false)]
    [InlineData("1000000000", true)]
    [InlineData("1000000000.001", false)]
    public void A_count_is_held_to_three_places_and_the_largest_a_batch_takes(string count, bool accepted)
    {
        decimal onHand = decimal.Parse(count, CultureInfo.InvariantCulture);

        TestValidationResult<SetOnHandCommand> result =
            _validator.TestValidate(new SetOnHandCommand(Guid.CreateVersion7(), onHand));

        if (accepted)
            result.ShouldNotHaveAnyValidationErrors();
        else
            result.ShouldHaveValidationErrorFor(c => c.OnHand);
    }

    [Fact]
    public void An_empty_product_id_is_refused()
    {
        _validator
            .TestValidate(new SetOnHandCommand(Guid.Empty, 1))
            .ShouldHaveValidationErrorFor(c => c.ProductId);
    }

    [Fact]
    public void Zero_is_a_valid_stock_take()
    {
        _validator
            .TestValidate(new SetOnHandCommand(Guid.CreateVersion7(), 0))
            .ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void An_omitted_count_is_refused_rather_than_read_as_zero()
    {
        _validator
            .TestValidate(new SetOnHandCommand(Guid.CreateVersion7(), null))
            .ShouldHaveValidationErrorFor(c => c.OnHand);
    }

    [Fact]
    public void An_empty_location_is_refused_and_an_omitted_one_is_left_to_the_handler()
    {
        _validator
            .TestValidate(new SetOnHandCommand(Guid.CreateVersion7(), 1, Guid.Empty))
            .ShouldHaveValidationErrorFor(c => c.LocationId);
        _validator
            .TestValidate(new SetOnHandCommand(Guid.CreateVersion7(), 1, LocationId: null))
            .ShouldNotHaveAnyValidationErrors();
    }
}
