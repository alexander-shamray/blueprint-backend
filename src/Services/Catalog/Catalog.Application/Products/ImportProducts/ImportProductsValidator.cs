using Catalog.Application.Products.Imports;
using FluentValidation;

namespace Catalog.Application.Products.ImportProducts;

/// <summary>The call's shape; a record whose values cannot stand is refused alone, by its handler.</summary>
public sealed class ImportProductsValidator : AbstractValidator<ImportProductsCommand>
{
    public ImportProductsValidator()
    {
        RuleFor(c => c.SellerId).NotEmpty();
        RuleFor(c => c.Records).NotNull();
        RuleFor(c => c.Records)
            .Must(records => records is null || records.Count <= ImportBatch.MaxRecords)
            .WithMessage($"A call holds at most {ImportBatch.MaxRecords} records.");
        RuleForEach(c => c.Records).NotNull().ChildRules(record =>
        {
            record.RuleFor(r => r.ExternalId).NotNull();
            record.RuleFor(r => r.Deleted).NotNull();
            record.When(
                r => r.Deleted == false,
                () =>
                {
                    record.RuleFor(r => r.AccountingName).NotNull();
                    record.RuleFor(r => r.Unit).NotNull();
                    record.RuleFor(r => r.Barcodes).NotNull();
                    record.RuleFor(r => r.ForSale).NotNull();
                });
        });
    }
}
