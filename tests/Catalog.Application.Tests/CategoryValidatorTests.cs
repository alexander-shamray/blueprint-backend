using Catalog.Application.Categories.CreateCategory;
using Catalog.Application.Categories.GetCategories;
using Catalog.Application.Categories.LocaliseCategory;
using Catalog.Application.Products.CategoriseProduct;
using Catalog.Domain.Categories;
using Catalog.Domain.Products;
using FluentValidation.Results;
using Shouldly;
using Xunit;

namespace Catalog.Application.Tests;

/// <summary>ADR-298's two writes' bounds and ADR-377's, each a field-keyed 400 (§10.5).</summary>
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

    private static readonly LocaliseCategoryValidator Localise = new();

    private static ValidationResult Localised(params CategoryLocalisationInput[]? localisations) =>
        Localise.Validate(new LocaliseCategoryCommand(Guid.CreateVersion7(), Guid.CreateVersion7(), localisations));

    [Fact]
    public void Localisations_at_their_bounds_pass_and_so_does_an_empty_list()
    {
        Localised(new CategoryLocalisationInput("sr-Latn-RS", new string('c', Category.MaxNameLength)))
            .IsValid.ShouldBeTrue();
        Localised().IsValid.ShouldBeTrue("an empty list removes every localisation");
    }

    [Theory]
    [InlineData("DE", "Licht", "Localisations[0].Locale")]
    [InlineData("", "Licht", "Localisations[0].Locale")]
    [InlineData("de", "", "Localisations[0].Name")]
    [InlineData("de", "Li\u200Bcht", "Localisations[0].Name")]
    public void A_localisation_out_of_form_is_refused_on_its_field(string locale, string name, string field)
    {
        Localised(new CategoryLocalisationInput(locale, name)).Errors.ShouldContain(f => f.PropertyName == field);
    }

    [Fact]
    public void An_omitted_list_a_null_entry_a_long_name_a_repeated_locale_and_too_many_are_each_refused()
    {
        CategoryLocalisationInput german = new("de", "Licht");

        Localised(null).Errors.ShouldHaveSingleItem().PropertyName.ShouldBe("Localisations");
        Localised([null!]).Errors.ShouldHaveSingleItem().PropertyName.ShouldBe("Localisations[0]");
        Localised(german with { Name = new string('c', Category.MaxNameLength + 1) })
            .Errors.ShouldHaveSingleItem().PropertyName.ShouldBe("Localisations[0].Name");
        Localised(german, german).Errors.ShouldHaveSingleItem().PropertyName.ShouldBe("Localisations");
        Localised(
                [.. Enumerable.Range(0, Category.MaxLocalisations + 1)
                    .Select(n => new CategoryLocalisationInput($"a{(char)('a' + n)}", "Licht"))])
            .Errors.ShouldHaveSingleItem().PropertyName.ShouldBe("Localisations");
    }

    [Fact]
    public void A_locale_the_tree_is_asked_for_is_bounded_and_held_to_no_form()
    {
        GetCategoriesValidator validator = new();

        validator.Validate(new GetCategoriesQuery()).IsValid.ShouldBeTrue();
        validator.Validate(new GetCategoriesQuery(new string('d', ProductLocalisation.MaxLocaleLength)))
            .IsValid.ShouldBeTrue();
        validator.Validate(new GetCategoriesQuery(new string('d', ProductLocalisation.MaxLocaleLength + 1)))
            .Errors.ShouldHaveSingleItem().PropertyName.ShouldBe(nameof(GetCategoriesQuery.Locale));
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
