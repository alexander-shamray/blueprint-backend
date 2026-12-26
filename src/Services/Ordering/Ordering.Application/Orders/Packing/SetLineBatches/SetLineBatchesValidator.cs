using Common.Application;
using FluentValidation;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.Packing.SetLineBatches;

/// <summary>The request's shape; what the line can hold is <see cref="Order.SetBatches"/>'s to judge.</summary>
public sealed class SetLineBatchesValidator : AbstractValidator<SetLineBatchesCommand>
{
    /// <summary>A bound on what one line stores and <c>OrderPacked</c> carries, far above a real shelf (ADR-359).
    /// </summary>
    public const int MaxBatches = 50;

    public SetLineBatchesValidator()
    {
        RuleFor(x => x.Batches).NotNull();
        this.RuleForList(
            x => x.Batches,
            MaxBatches,
            $"A line names at most {MaxBatches} batches.",
            each: batches => batches.ChildRules(batch =>
            {
                batch.RuleFor(b => b.Code).NotEmpty().MaximumLength(LineBatch.MaxCodeLength);
                batch.RuleFor(b => b.Quantity).NotNull();
            }),
            whole: () => RuleFor(x => x.Batches)
                .Must(batches => batches.All(batch => batch is not null))
                .WithMessage("A line cannot name a null batch."));
    }
}
