using System.Buffers;
using System.Buffers.Text;
using System.Security.Cryptography;
using Ordering.Domain.Carts;

namespace Ordering.Application.Carts.Sharing;

/// <summary>What a share link carries: kept as it is, for it opens no more than its own row holds (ADR-355).</summary>
public static class SharedCartToken
{
    public const int Bytes = 32;

    public static SharedCartKey Mint() => new(Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(Bytes)));

    /// <summary>Null for what no link could carry, which is answered as an unknown one is.</summary>
    public static SharedCartKey? Read(string? token)
    {
        Span<byte> bytes = stackalloc byte[Bytes];

        // Written over, so that two spellings of the same bytes are one key.
        return Base64Url.DecodeFromChars(token, bytes, out _, out int written) == OperationStatus.Done &&
            written == Bytes
                ? new SharedCartKey(Base64Url.EncodeToString(bytes))
                : null;
    }
}
