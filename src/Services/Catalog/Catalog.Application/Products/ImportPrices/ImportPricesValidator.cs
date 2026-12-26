using Catalog.Application.Products.Imports;
using Common.Application;
using FluentValidation;

namespace Catalog.Application.Products.ImportPrices;

/// <summary>The call's shape; a record whose values cannot stand is refused alone, by its handler.</summary>
public sealed class ImportPricesValidator : AbstractValidator<ImportPricesCommand>
{
    public ImportPricesValidator()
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
                record.RuleFor(r => r.Amount).NotNull();
                record.RuleFor(r => r.Currency).NotNull();
            }));
    }
}
