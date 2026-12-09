using Common.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Common.Infrastructure.Persistence;

/// <summary>A quantity's column, at the finest unit's scale rather than a context's money precision.</summary>
public static class QuantityColumn
{
    public const int Precision = 19;

    public static PropertyBuilder<decimal> HasQuantityPrecision(this PropertyBuilder<decimal> property) =>
        property.HasPrecision(Precision, UnitsOfMeasure.MaxDecimalPlaces);
}
