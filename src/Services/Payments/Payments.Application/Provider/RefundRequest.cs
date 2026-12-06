namespace Payments.Application.Provider;

/// <summary>Keyed by the caller's refund id, since an order may be refunded more than once.</summary>
public sealed record RefundRequest(Guid RefundId, string Reference, decimal Amount, string Currency, string Reason)
{
    public string IdempotencyKey => $"refund:{RefundId}";

    /// <summary>The id of the refund that returns an order's one-step capture, the same on every retry.</summary>
    /// <remarks>ADR-234: the order's id under a fixed mask, so no refund keyed by an order's id replays it.</remarks>
    public static Guid OneStepRefundId(Guid orderId) => Masked(orderId, OneStepMask);

    /// <summary>The id of the refund that returns money taken after an order's cancellation (ADR-255).</summary>
    /// <remarks>A mask of its own, so it replays neither the one-step refund nor a refund keyed by the order.</remarks>
    public static Guid LateRefundId(Guid orderId) => Masked(orderId, LateMask);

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
}
