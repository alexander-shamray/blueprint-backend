using Common.Domain;

namespace Common.Application;

/// <summary>A version 2 quantity as its column holds it, or refused (ADR-282).</summary>
/// <remarks>The column would round a finer one without a word, so §9.8's error queue takes it (ADR-268).</remarks>
public static class ExactQuantity
{
    public static decimal Of(decimal quantity, string contract) =>
        decimal.Round(quantity, UnitsOfMeasure.MaxDecimalPlaces) == quantity
            ? quantity
            : throw new ContractMappingException(
                $"A quantity of {quantity} on {contract}, finer than any unit allows.");
}
