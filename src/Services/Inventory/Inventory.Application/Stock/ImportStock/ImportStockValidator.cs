using FluentValidation;

namespace Inventory.Application.Stock.ImportStock;

/// <summary>The call's shape; a record whose figures cannot stand is refused alone, by the handler.</summary>
public sealed class ImportStockValidator : AbstractValidator<ImportStockCommand>
{
    public ImportStockValidator()
    {
        RuleFor(c => c.LocationId).NotEmpty();
        RuleFor(c => c.ReadId).NotEmpty();
        RuleFor(c => c.Last).NotNull();

        // A name, matched exactly: Enum.TryParse would take a number or any casing too.
        RuleFor(c => c.Kind)
            .NotEmpty()
            .Must(value => value is null || Enum.IsDefined(typeof(ImportKind), value))
            .WithMessage($"'{{PropertyName}}' must be one of: {string.Join(", ", Enum.GetNames<ImportKind>())}.");

        RuleFor(c => c.Records).NotNull();
        RuleFor(c => c.Records)
            .Must(records => records is null || records.Count <= ImportStockCommand.MaxRecords)
            .WithMessage($"A page holds at most {ImportStockCommand.MaxRecords} records.");
        RuleForEach(c => c.Records).NotNull().ChildRules(record =>
        {
            record.RuleFor(r => r.ProductId).NotEmpty();
            record.RuleFor(r => r.OnHand).NotNull();
        });

        RuleFor(c => c.SettledOrderIds)
            .Must(orders => orders is null || orders.Count <= ImportStockCommand.MaxSettledOrders)
            .WithMessage($"A read settles at most {ImportStockCommand.MaxSettledOrders} orders.");
        RuleForEach(c => c.SettledOrderIds).NotEmpty();

        // An earlier page that settled would show a sold unit as available until the page with its batch arrived.
        RuleFor(c => c.SettledOrderIds)
            .Must(orders => orders is null or { Count: 0 })
            .When(c => c.Last == false)
            .WithMessage("Only a read's final page settles orders.");
        RuleFor(c => c.AsOf).NotNull().When(c => c.Last == true);
        RuleFor(c => c.AsOf).Null().When(c => c.Last == false);
    }
}
