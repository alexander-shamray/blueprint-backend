using Catalog.Application.Products.Imports;
using Common.Application;
using FluentValidation;

namespace Catalog.Application.Products.ImportProducts;

/// <summary>The call's shape; a record whose values cannot stand is refused alone, by its handler.</summary>
public sealed class ImportProductsValidator : AbstractValidator<ImportProductsCommand>
{
    public ImportProductsValidator()
    {
        RuleFor(c => c.SellerId).NotEmpty();
        RuleFor(c => c.Records).NotNull();
        this.RuleForList(
            c => c.Records,
            ImportBatch.MaxRecords,
            $"A call holds at most {ImportBatch.MaxRecords} records.",
            each: records => records.NotNull().ChildRules(record =>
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
            }));
    }
}
