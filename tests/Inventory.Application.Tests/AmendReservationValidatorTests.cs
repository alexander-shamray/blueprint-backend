using Common.Contracts.Ordering.V1;
using FluentValidation.TestHelper;
using Inventory.Application.Reservations.Amend;
using Inventory.Domain.Reservations;
using Inventory.Domain.Stock;
using Xunit;

namespace Inventory.Application.Tests;

public class AmendReservationValidatorTests
{
    private readonly AmendReservationValidator _validator = new();

    [Fact]
    public void A_zero_quantity_is_accepted_since_the_line_stays_at_nothing()
    {
        _validator
            .TestValidate(new AmendReservationCommand(Guid.CreateVersion7(), 1, [new(ProductId.New(), 0)]))
            .ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void A_negative_quantity_and_one_past_the_contract_ceiling_are_refused()
    {
        _validator
            .TestValidate(new AmendReservationCommand(Guid.CreateVersion7(), 1, [new(ProductId.New(), -1)]))
            .ShouldHaveValidationErrorFor("Lines[0].Quantity");
        _validator
            .TestValidate(
                new AmendReservationCommand(
                    Guid.CreateVersion7(),
                    1,
                    [new(ProductId.New(), OrderLimits.MaxQuantity + 1)]))
            .ShouldHaveValidationErrorFor("Lines[0].Quantity");
    }

    [Fact]
    public void Revision_zero_is_refused_since_it_is_the_placement()
    {
        _validator
            .TestValidate(new AmendReservationCommand(Guid.CreateVersion7(), 0, [new(ProductId.New(), 1)]))
            .ShouldHaveValidationErrorFor(c => c.Revision);
    }

    [Fact]
    public void No_lines_a_repeated_product_and_more_lines_than_an_order_carries_are_refused()
    {
        ProductId product = ProductId.New();
        ReservationLine[] many =
            [.. Enumerable.Range(0, OrderLimits.MaxLines + 1).Select(_ => new ReservationLine(ProductId.New(), 1))];

        _validator
            .TestValidate(new AmendReservationCommand(Guid.CreateVersion7(), 1, []))
            .ShouldHaveValidationErrorFor(c => c.Lines);
        _validator
            .TestValidate(new AmendReservationCommand(Guid.CreateVersion7(), 1, [new(product, 1), new(product, 2)]))
            .ShouldHaveValidationErrorFor(c => c.Lines);
        _validator
            .TestValidate(new AmendReservationCommand(Guid.CreateVersion7(), 1, many))
            .ShouldHaveValidationErrorFor(c => c.Lines);
    }

    [Fact]
    public void An_empty_order_id_is_refused()
    {
        _validator
            .TestValidate(new AmendReservationCommand(Guid.Empty, 1, [new(ProductId.New(), 1)]))
            .ShouldHaveValidationErrorFor(c => c.OrderId);
    }
}
