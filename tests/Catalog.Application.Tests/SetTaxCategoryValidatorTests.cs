using Catalog.Application.Products.SetTaxCategory;
using Common.Domain;
using Shouldly;
using Xunit;

namespace Catalog.Application.Tests;

/// <summary>A category the aggregate would refuse is a field-keyed 400 first (§10.5, ADR-340).</summary>
public class SetTaxCategoryValidatorTests
{
    private static readonly SetTaxCategoryValidator Validator = new();

    private static SetTaxCategoryCommand Valid() => new(Guid.CreateVersion7(), Guid.CreateVersion7(), "reduced-2");

    [Fact]
    public void A_code_at_its_bound_passes()
    {
        Validator.Validate(Valid()).IsValid.ShouldBeTrue();
        Validator.Validate(Valid() with { TaxCategory = new string('a', OpenCode.MaxLength) }).IsValid.ShouldBeTrue();
    }

    public static TheoryData<string, SetTaxCategoryCommand> Invalid() => new()
    {
        // An omitted CommandId binds as Guid.Empty, one shared idempotency key rather than an absent one (§8.5).
        { "CommandId", Valid() with { CommandId = Guid.Empty } },
        { "ProductId", Valid() with { ProductId = Guid.Empty } },
        { "TaxCategory", Valid() with { TaxCategory = null } },
        { "TaxCategory", Valid() with { TaxCategory = "" } },
        { "TaxCategory", Valid() with { TaxCategory = "Reduced" } },
        { "TaxCategory", Valid() with { TaxCategory = "reduced rate" } },
        { "TaxCategory", Valid() with { TaxCategory = new string('a', OpenCode.MaxLength + 1) } }
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void An_invalid_command_is_refused_on_its_field(string field, SetTaxCategoryCommand command)
    {
        Validator.Validate(command).Errors.ShouldContain(e => e.PropertyName == field);
    }
}
