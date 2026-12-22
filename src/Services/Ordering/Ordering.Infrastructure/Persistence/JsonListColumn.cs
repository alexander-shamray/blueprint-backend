using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ordering.Infrastructure.Persistence;

/// <summary>A list as a JSON column, read whole with its owner and never queried by: what a line or a charge was
/// given (ADR-339), and what a line was packed from (ADR-359).</summary>
internal static class JsonListColumn
{
    extension<T>(PropertyBuilder<IReadOnlyList<T>> property)
    {
        /// <summary>Defaulted to none, for a row the release beside this inserts (§7.4).</summary>
        public void HasJsonList() =>
            property
                .HasConversion(
                    items => JsonSerializer.Serialize(items, (JsonSerializerOptions?)null),
                    json => JsonSerializer.Deserialize<List<T>>(json, (JsonSerializerOptions?)null)!,
                    new ValueComparer<IReadOnlyList<T>>(
                        (a, b) => a!.SequenceEqual(b!),
                        v => v.Aggregate(0, (h, item) => HashCode.Combine(h, item)),
                        v => v.ToList()))
                .HasColumnType("nvarchar(max)")
                .HasDefaultValueSql("N'[]'");
    }
}
