using FluentValidation.Results;
using Privacy.Application.ErasureRequests.AmendResponders;
using Privacy.Domain.ErasureRequests;
using Shouldly;
using Xunit;

namespace Privacy.Application.Tests;

public class AmendErasureRespondersValidatorTests
{
    [Fact]
    public void A_plain_reason_passes()
    {
        new AmendErasureRespondersValidator().Validate(Amendment("Ordering retired; DPO ticket 4411."))
            .IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData("retired\r\nApproved by: dpo")]
    [InlineData("retired \u202Eroloc")]
    [InlineData("retired\u0000")]
    [InlineData("retired\u2028x")]
    public void A_reason_with_a_control_format_or_separator_character_fails(string reason)
    {
        ValidationResult result = new AmendErasureRespondersValidator().Validate(Amendment(reason));

        result.Errors.ShouldHaveSingleItem().PropertyName.ShouldBe(nameof(AmendErasureRespondersCommand.Reason));
    }

    [Fact]
    public void More_names_than_a_request_can_hold_are_one_failure_whatever_they_are()
    {
        AmendErasureRespondersValidator validator = new();
        AmendErasureRespondersCommand amendment = Amendment("Ordering retired; DPO ticket 4411.");
        string[] many = [null!, .. Enumerable.Repeat("Not A Name", ErasureRequest.MaxResponders)];

        validator.Validate(amendment with { Add = many })
            .Errors.ShouldHaveSingleItem().PropertyName.ShouldBe(nameof(AmendErasureRespondersCommand.Add));
        validator.Validate(amendment with { Remove = many })
            .Errors.ShouldHaveSingleItem().PropertyName.ShouldBe(nameof(AmendErasureRespondersCommand.Remove));
        validator.Validate(amendment with { Remove = [null!, "Not A Name"] })
            .Errors.Select(e => e.PropertyName).ShouldBe(["Remove[0]"]);
    }

    [Fact]
    public void The_most_names_are_as_many_as_the_width_of_the_set_can_hold()
    {
        static int Joined(int names) => string.Join(',', Enumerable.Repeat("a", names)).Length;

        Joined(ErasureRequest.MaxResponders).ShouldBeLessThanOrEqualTo(ErasureRequest.MaxRespondersLength);
        Joined(ErasureRequest.MaxResponders + 1).ShouldBeGreaterThan(ErasureRequest.MaxRespondersLength);
    }

    private static AmendErasureRespondersCommand Amendment(string reason) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), [], ["ordering"], reason);
}
