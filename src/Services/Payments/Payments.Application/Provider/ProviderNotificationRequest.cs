namespace Payments.Application.Provider;

/// <summary>An inbound request as it arrived: the bytes that were signed, and every header.</summary>
public sealed record ProviderNotificationRequest(
    ReadOnlyMemory<byte> Body,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Headers);
