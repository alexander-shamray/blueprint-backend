using System.Buffers.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Ordering.Application.Carts.Sharing;
using Ordering.Domain.Carts;

namespace Ordering.Infrastructure.Carts;

/// <summary>What the three tables that name a shared cart map alike (ADR-355).</summary>
internal static class SharedCartMapping
{
    private static readonly ValueConverter<SharedCartKey, byte[]> Key =
        new(key => ToBytes(key), bytes => new SharedCartKey(Base64Url.EncodeToString(bytes)));

    /// <summary>As bytes, since the column's collation would take two tokens that differ in case for one.</summary>
    internal static byte[] ToBytes(SharedCartKey key) => Base64Url.DecodeFromChars(key.Token);

    internal static PropertyBuilder<TKey> MapToken<TKey>(this PropertyBuilder<TKey> property) =>
        property
            .HasConversion(Key)
            .HasColumnName("SharedCartToken")
            .HasMaxLength(SharedCartToken.Bytes)
            .IsFixedLength();

    internal static PropertyBuilder<IReadOnlyList<CartLine>> MapLines(
        this PropertyBuilder<IReadOnlyList<CartLine>> property) =>
        property
            .HasConversion(
                lines => CartJson.Write(lines),
                json => CartJson.ReadLines(json),
                Whole<CartLine>())
            .HasColumnType("nvarchar(max)");

    /// <summary>A list that is only ever replaced, compared by what it holds.</summary>
    internal static ValueComparer<IReadOnlyList<T>> Whole<T>() =>
        new(
            (a, b) => a!.SequenceEqual(b!),
            v => v.Aggregate(0, (h, item) => HashCode.Combine(h, item)),
            v => v.ToList());
}
