using Catalog.Application.Categories.CreateCategory;
using Catalog.Application.Products.CategoriseProduct;
using Catalog.Domain.Categories;
using FluentValidation.Results;
using Shouldly;
using Xunit;

namespace Catalog.Application.Tests;

/// <summary>ADR-297's two writes' bounds, each a field-keyed 400 (§10.5).</summary>
public class CategoryValidatorTests
{
    private static readonly CreateCategoryValidator Create = new();

    private static readonly CategoriseProductValidator Categorise = new();

    [Fact]
    public void A_category_at_its_bounds_passes_as_a_root_and_as_a_child()
    {
        Create.Validate(new CreateCategoryCommand(Guid.CreateVersion7(), new string('c', Category.MaxNameLength)))
            .IsValid.ShouldBeTrue();
        Create.Validate(new CreateCategoryCommand(Guid.CreateVersion7(), "Desk lamps", Guid.CreateVersion7()))
            .IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("Desk\nlamps")]
    [InlineData("Desk\u200Blamps")]
    public void An_empty_or_invisible_name_is_refused_on_its_field(string name)
    {
        ValidationResult result = Create.Validate(new CreateCategoryCommand(Guid.CreateVersion7(), name));

        result.Errors.ShouldContain(f => f.PropertyName == nameof(CreateCategoryCommand.Name));
    }

    [Fact]
    public void A_name_past_its_bound_an_empty_key_and_an_empty_parent_are_each_refused_on_their_field()
    {
        ValidationResult result = Create.Validate(
            new CreateCategoryCommand(Guid.Empty, new string('c', Category.MaxNameLength + 1), Guid.Empty));

        result.Errors.Select(f => f.PropertyName).ShouldBe(
            [
                nameof(CreateCategoryCommand.CommandId),
                nameof(CreateCategoryCommand.Name),
                nameof(CreateCategoryCommand.ParentId)
            ],
            ignoreOrder: true);
    }

    [Fact]
    public void A_categorisation_passes_with_a_category_or_none_and_refuses_each_empty_id()
    {
        Categorise.Validate(new CategoriseProductCommand(Guid.CreateVersion7(), Guid.CreateVersion7(), null))
            .IsValid.ShouldBeTrue("a null takes the product out of every category");
        Categorise.Validate(
                new CategoriseProductCommand(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7()))
            .IsValid.ShouldBeTrue();

        ValidationResult result = Categorise.Validate(new CategoriseProductCommand(Guid.Empty, Guid.Empty, Guid.Empty));

        result.Errors.Select(f => f.PropertyName).ShouldBe(
            [
                nameof(CategoriseProductCommand.CommandId),
                nameof(CategoriseProductCommand.ProductId),
                nameof(CategoriseProductCommand.CategoryId)
            ],
            ignoreOrder: true);
    }
}
