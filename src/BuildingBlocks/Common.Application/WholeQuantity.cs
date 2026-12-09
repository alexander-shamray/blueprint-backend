namespace Common.Application;

/// <summary>A version 2 quantity as the integer its store still holds (ADR-281).</summary>
/// <remarks>A fraction is refused, as the column would cut it and say nothing (ADR-281).</remarks>
public static class WholeQuantity
{
    public static int Of(decimal quantity, string contract) =>
        decimal.IsInteger(quantity) && quantity is >= int.MinValue and <= int.MaxValue
            ? (int)quantity
            : throw new ContractMappingException(
                $"A quantity of {quantity} on {contract}, where this release stores whole ones alone.");
}
