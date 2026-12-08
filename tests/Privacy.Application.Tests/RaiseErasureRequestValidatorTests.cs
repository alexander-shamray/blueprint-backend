using FluentValidation.Results;
using Privacy.Application.ErasureRequests.RaiseErasureRequest;
using Shouldly;
using Xunit;

namespace Privacy.Application.Tests;

public class RaiseErasureRequestValidatorTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("Customer")]
    [InlineData("Worker")]
    public void A_subject_of_a_known_kind_or_of_none_passes(string? kind)
    {
        ValidationResult result = new RaiseErasureRequestValidator()
            .Validate(new RaiseErasureRequestCommand(Guid.CreateVersion7(), kind));

        result.IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("worker")]
    [InlineData("1")]
    [InlineData("Customer,Worker")]
    public void A_kind_that_is_not_one_of_the_names_is_a_field_keyed_failure_that_lists_them(string kind)
    {
        ValidationResult result = new RaiseErasureRequestValidator()
            .Validate(new RaiseErasureRequestCommand(Guid.CreateVersion7(), kind));

        ValidationFailure failure = result.Errors.ShouldHaveSingleItem();
        failure.PropertyName.ShouldBe(nameof(RaiseErasureRequestCommand.SubjectKind));
        failure.ErrorMessage.ShouldContain("Customer, Worker");
    }

    [Fact]
    public void An_empty_subject_is_a_field_keyed_failure()
    {
        ValidationResult result = new RaiseErasureRequestValidator()
            .Validate(new RaiseErasureRequestCommand(Guid.Empty));

        result.Errors.ShouldHaveSingleItem().PropertyName.ShouldBe(nameof(RaiseErasureRequestCommand.SubjectId));
    }
}
