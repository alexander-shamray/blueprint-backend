namespace Payments.Application.Provider;

/// <summary>What a channel can do, so a command it cannot serve is refused before any call.</summary>
public sealed record ProviderCapabilities(
    bool HoldBeforeCapture,
    bool PartialCapture,
    bool PartialRefund,
    bool Void,
    bool ReadByKey);
