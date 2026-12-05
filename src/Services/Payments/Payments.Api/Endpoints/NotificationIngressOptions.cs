using System.ComponentModel.DataAnnotations;

namespace Payments.Api.Endpoints;

/// <summary>ADR-245's budgets for the notification ingress: one window a sending address, and one a channel.</summary>
/// <remarks>ADR-245: a sender past either is told to wait, and its event is one the provider sends again.</remarks>
public sealed class NotificationIngressOptions
{
    public const string SectionName = "Payments:Notifications";

    /// <summary>Signed requests one channel may make in a window.</summary>
    [Range(1, 100_000)]
    public int PermitLimit { get; set; } = 600;

    /// <summary>Requests one address may send in a window before any signature is read, signed or not.</summary>
    [Range(1, 1_000_000)]
    public int AddressPermitLimit { get; set; } = 6000;

    /// <summary>The window's length.</summary>
    [Range(1, 3600)]
    public int WindowSeconds { get; set; } = 60;
}
