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
    /// <remarks>ADR-322: a fourth mask with the revision folded into its last four bytes, so each revision has its
    /// own id and a retry of one replays it.</remarks>
    public static Guid AmendmentRefundId(Guid orderId, int revision)
    {
        Span<byte> bytes = stackalloc byte[16];
        Masked(orderId, AmendmentMask).TryWriteBytes(bytes);

        for (int i = 0; i < 4; i++)
            bytes[12 + i] ^= (byte)(revision >> (8 * i));

        return new Guid(bytes);
    }

    /// <summary>Whether an id is the one <see cref="AmendmentRefundId"/> gives the order at some revision.</summary>
    /// <remarks>ADR-322: the mask undoes itself, and only the four bytes the revision is folded into differ.</remarks>
    public static bool IsAmendmentRefundOf(Guid refundId, Guid orderId)
    {
        Span<byte> unmasked = stackalloc byte[16];
        Masked(refundId, AmendmentMask).TryWriteBytes(unmasked);
        Span<byte> order = stackalloc byte[16];
        orderId.TryWriteBytes(order);

        for (int i = 0; i < 12; i++)
        {
            if (unmasked[i] != order[i])
                return false;
        }

        return true;
    }

    /// <summary>The orders whose own refund or void an id would stand for, were any of them a payment's.</summary>
    /// <remarks>ADR-258: a mask undoes itself and a void is keyed by its order, so the id is tried as each. An
    /// amendment's id is not among them, since its revision cannot be read back; see
    /// <see cref="IsAmendmentRefundOf"/> (ADR-322).</remarks>
    public static IReadOnlyList<Guid> OrdersReserving(Guid refundId) =>
    [
        refundId,
        Masked(refundId, OneStepMask),
        Masked(refundId, LateMask),
        Masked(refundId, CancellationMask)
    ];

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

    private static ReadOnlySpan<byte> AmendmentMask =>
        [0x61, 0x6d, 0x65, 0x6e, 0x64, 0x65, 0x64, 0x2d, 0x72, 0x65, 0x66, 0x75, 0x6e, 0x64, 0x2d, 0x31];
}
