using Common.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Common.Infrastructure.Persistence;

/// <summary>A quantity's column: its scale the finest unit's, never the money precision a context defaults to.</summary>
public static class QuantityColumn
{
    public const int Precision = 19;

    public static PropertyBuilder<decimal> HasQuantityPrecision(this PropertyBuilder<decimal> property) =>
        property.HasPrecision(Precision, UnitsOfMeasure.MaxDecimalPlaces);
}
