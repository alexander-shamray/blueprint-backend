using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Ordering.Domain.Carts;

namespace Ordering.Application.Carts.Visitors;

/// <summary>The secret that names a visitor's cart, which the platform answers once and keeps a hash of (ADR-350).
/// </summary>
public static class VisitorToken
{
    /// <summary>In characters a header takes as they are.</summary>
    public static string Mint() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(SHA256.HashSizeInBytes));

    /// <summary>Unsalted, since the secret is random and as long as the hash, so there is nothing to guess.</summary>
    public static VisitorCartKey KeyOf(string token) =>
        new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))));
}
