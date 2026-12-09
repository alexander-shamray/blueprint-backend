using FluentValidation;

namespace Catalog.Application.Products.IdentifyProduct;

/// <summary>The user-input half of the boundary, a field-keyed 400 before any handler runs (§6.3, §10.5).</summary>
public sealed class IdentifyProductValidator : AbstractValidator<IdentifyProductCommand>
{
    public IdentifyProductValidator()
    {
        // Guid.Empty would be one key for all of a caller's requests (§8.5); validation runs before a claim (§6.3).
        RuleFor(x => x.CommandId).NotEmpty();
        RuleFor(x => x.ProductId).NotEmpty();

        IdentifierRules.ExternalId(this, x => x.ExternalId);
        IdentifierRules.AccountingName(this, x => x.AccountingName);
        RuleFor(x => x.Barcodes).NotNull();
        IdentifierRules.Barcodes(this, x => x.Barcodes);
    }
}
