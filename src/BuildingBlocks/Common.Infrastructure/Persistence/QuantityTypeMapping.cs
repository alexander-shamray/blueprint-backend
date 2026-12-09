using System.Data.Common;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage;

namespace Common.Infrastructure.Persistence;

/// <summary>An <c>int</c> column this release still reads once the next has made it a decimal (ADR-281).</summary>
/// <remarks>EF's own mapping asks for <c>GetInt32</c>, which refuses a decimal column however whole its value.</remarks>
public sealed class QuantityTypeMapping : IntTypeMapping
{
    private static readonly MethodInfo GetValue =
        typeof(DbDataReader).GetMethod(nameof(DbDataReader.GetValue), [typeof(int)])!;

    private static readonly MethodInfo Whole =
        typeof(QuantityTypeMapping).GetMethod(nameof(ToWhole), BindingFlags.NonPublic | BindingFlags.Static)!;

    public QuantityTypeMapping()
        : base("int")
    {
    }

    private QuantityTypeMapping(RelationalTypeMappingParameters parameters)
        : base(parameters)
    {
    }

    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) =>
        new QuantityTypeMapping(parameters);

    public override MethodInfo GetDataReaderMethod() => GetValue;

    public override Expression CustomizeDataReaderExpression(Expression expression) =>
        Expression.Call(Whole, expression);

    // A fraction is thrown on, since Convert.ToInt32 would round it and the aggregate would write that back.
    private static int ToWhole(object stored) =>
        stored switch
        {
            int whole => whole,
            decimal quantity when decimal.IsInteger(quantity) => (int)quantity,
            _ => throw new InvalidOperationException($"A stored quantity of {stored} is not a whole number.")
        };
}

public static class QuantityPropertyExtensions
{
    public static PropertyBuilder<int> HasQuantityMapping(this PropertyBuilder<int> property)
    {
        property.Metadata.SetTypeMapping(new QuantityTypeMapping());
        return property;
    }
}
