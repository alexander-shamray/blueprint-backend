using Catalog.Application.Products.DraftProduct;
using Catalog.Application.Products.PublishDraft;
using Catalog.Application.Products.SetSuspension;
using Catalog.Domain.Products;
using Shouldly;
using Xunit;

namespace Catalog.Application.Tests;

/// <summary>The three writes ADR-291 and ADR-292 add, each refused on its field before any handler runs.</summary>
public class DraftAndSuspensionValidatorTests
{
    private static readonly DraftProductValidator Drafts = new();

    private static readonly PublishDraftValidator Publications = new();

    private static readonly SetSuspensionValidator Suspensions = new();

    private static DraftProductCommand Draft() => new(Guid.CreateVersion7(), "Walnut desk");

    private static SetSuspensionCommand Suspension() =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), SuspensionSide.Operator, true);

    [Fact]
    public void A_draft_passes_with_a_whole_price_or_none()
    {
        Drafts.Validate(Draft()).IsValid.ShouldBeTrue();
        Drafts.Validate(Draft() with { Amount = 19.99m, Currency = "EUR" }).IsValid.ShouldBeTrue();
    }

    public static TheoryData<string, DraftProductCommand> InvalidDrafts() => new()
    {
        { "CommandId", Draft() with { CommandId = Guid.Empty } },
        { "Name", Draft() with { Name = " " } },
        { "Name", Draft() with { Name = "Desk‮" } },
        // Half a price would reach Money.Of as a 500, so either half alone is the other's 400.
        { "Currency", Draft() with { Amount = 19.99m } },
        { "Amount", Draft() with { Currency = "EUR" } },
        { "Amount", Draft() with { Amount = -1m, Currency = "EUR" } }
    };

    [Theory]
    [MemberData(nameof(InvalidDrafts))]
    public void An_invalid_draft_is_refused_on_its_field(string field, DraftProductCommand command)
    {
        Drafts.Validate(command).Errors.ShouldContain(e => e.PropertyName == field, $"{field} should be refused");
    }

    [Fact]
    public void A_publication_needs_both_ids()
    {
        Publications.Validate(new PublishDraftCommand(Guid.CreateVersion7(), Guid.CreateVersion7())).IsValid
            .ShouldBeTrue();
        Publications.Validate(new PublishDraftCommand(Guid.Empty, Guid.CreateVersion7())).Errors
            .ShouldContain(e => e.PropertyName == "CommandId");
        Publications.Validate(new PublishDraftCommand(Guid.CreateVersion7(), Guid.Empty)).Errors
            .ShouldContain(e => e.PropertyName == "ProductId");
    }

    public static TheoryData<string, SetSuspensionCommand> InvalidSuspensions() => new()
    {
        { "CommandId", Suspension() with { CommandId = Guid.Empty } },
        { "ProductId", Suspension() with { ProductId = Guid.Empty } },
        // Omitted binds as null, so `{}` is a 400 rather than a lifted suspension.
        { "Suspended", Suspension() with { Suspended = null } },
        { "Side", Suspension() with { Side = (SuspensionSide)0 } }
    };

    [Theory]
    [MemberData(nameof(InvalidSuspensions))]
    public void An_invalid_suspension_is_refused_on_its_field(string field, SetSuspensionCommand command)
    {
        Suspensions.Validate(Suspension()).IsValid.ShouldBeTrue();
        Suspensions.Validate(command).Errors.ShouldContain(e => e.PropertyName == field, $"{field} should be refused");
    }
}
