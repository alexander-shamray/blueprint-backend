using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Ordering.Domain.Orders;

namespace Ordering.Infrastructure.Persistence;

/// <summary>What a line or a charge was given, as a JSON column: read whole with its owner, never queried by
/// (ADR-339).</summary>
internal static class GrantedDiscountsColumn
{
    extension(PropertyBuilder<IReadOnlyList<GrantedDiscount>> property)
    {
        /// <summary>Defaulted to none, for a row the release beside this inserts (§7.4).</summary>
        public void HasGrantedDiscounts() =>
            property
                .HasConversion(
                    discounts => JsonSerializer.Serialize(discounts, (JsonSerializerOptions?)null),
                    json => JsonSerializer.Deserialize<List<GrantedDiscount>>(json, (JsonSerializerOptions?)null)!,
                    new ValueComparer<IReadOnlyList<GrantedDiscount>>(
                        (a, b) => a!.SequenceEqual(b!),
                        v => v.Aggregate(0, (h, discount) => HashCode.Combine(h, discount)),
                        v => v.ToList()))
                .HasColumnType("nvarchar(max)")
                .HasDefaultValueSql("N'[]'");
    }
}
