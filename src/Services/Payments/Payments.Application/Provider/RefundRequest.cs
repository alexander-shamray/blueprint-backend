using System.Security.Cryptography;

namespace Payments.Application.Provider;

/// <summary>Keyed by the caller's refund id, since an order may be refunded more than once.</summary>
public sealed record RefundRequest(Guid RefundId, string Reference, decimal Amount, string Currency, string Reason)
{
    public string IdempotencyKey => $"refund:{RefundId}";

    /// <summary>The id of the refund that returns an order's one-step capture, the same on every retry.</summary>
    /// <remarks>ADR-234: the order's id under a fixed mask, so no refund keyed by an order's id replays it.</remarks>
    public static Guid OneStepRefundId(Guid orderId) => Masked(orderId, OneStepMask);

    /// <summary>The id of the refund that returns money taken after an order's cancellation.</summary>
    /// <remarks>ADR-255: its own mask, so it replays neither the one-step refund nor one keyed by the order.</remarks>
    public static Guid LateRefundId(Guid orderId) => Masked(orderId, LateMask);

    /// <summary>The id of the refund that returns a captured payment when its order is cancelled.</summary>
    /// <remarks>ADR-257: a third mask, so it replays neither of the two above nor a refund keyed by order.</remarks>
    public static Guid CancellationRefundId(Guid orderId) => Masked(orderId, CancellationMask);

    /// <summary>The id of the refund that returns what an amendment at a revision took off a captured total.</summary>
    /// <remarks>ADR-325: an HMAC of the revision under the payment's own key, so each revision has its own id, a
    /// retry of one replays it, and no caller can work out one to take first.</remarks>
    public static Guid AmendmentRefundId(Guid refundIdKey, int revision)
    {
        Span<byte> data = stackalloc byte[4];

        for (int i = 0; i < data.Length; i++)
            data[i] = (byte)(revision >> (8 * i));

        return Keyed(refundIdKey, data);
    }

    /// <summary>The orders whose own refund or void an id would stand for, were any of them a payment's.</summary>
    /// <remarks>ADR-258: a mask undoes itself and a void is keyed by its order, so the id is tried as each. An
    /// amendment's id and a supplement's are no order's, and no caller can work them out (ADR-325, ADR-372).</remarks>
    public static IReadOnlyList<Guid> OrdersReserving(Guid refundId) =>
    [
        refundId,
        Masked(refundId, OneStepMask),
        Masked(refundId, LateMask),
        Masked(refundId, CancellationMask)
    ];

    // The words RefundIds passes are longer than a revision's four bytes, so no word's id is a revision's.
    internal static Guid Keyed(Guid refundIdKey, ReadOnlySpan<byte> data)
    {
        Span<byte> key = stackalloc byte[16];
        refundIdKey.TryWriteBytes(key);
        Span<byte> mac = stackalloc byte[HMACSHA256.HashSizeInBytes];
        HMACSHA256.HashData(key, data, mac);

        return new Guid(mac[..16]);
    }

    private static Guid Masked(Guid orderId, ReadOnlySpan<byte> mask)
    {
        Span<byte> bytes = stackalloc byte[16];
        orderId.TryWriteBytes(bytes);

        for (int i = 0; i < bytes.Length; i++)
            bytes[i] ^= mask[i];

        return new Guid(bytes);
    }

    private static ReadOnlySpan<byte> OneStepMask =>
        [0x6f, 0x6e, 0x65, 0x2d, 0x73, 0x74, 0x65, 0x70, 0x2d, 0x72, 0x65, 0x66, 0x75, 0x6e, 0x64, 0x21];

    private static ReadOnlySpan<byte> LateMask =>
        [0x6c, 0x61, 0x74, 0x65, 0x2d, 0x70, 0x61, 0x79, 0x6d, 0x65, 0x6e, 0x74, 0x2d, 0x72, 0x65, 0x66];

    private static ReadOnlySpan<byte> CancellationMask =>
        [0x63, 0x61, 0x6e, 0x63, 0x65, 0x6c, 0x6c, 0x65, 0x64, 0x2d, 0x72, 0x65, 0x66, 0x75, 0x6e, 0x64];
}
