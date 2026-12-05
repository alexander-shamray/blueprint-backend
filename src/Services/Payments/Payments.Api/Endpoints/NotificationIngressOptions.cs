using System.ComponentModel.DataAnnotations;

namespace Payments.Api.Endpoints;

/// <summary>ADR-236's budget for the notification ingress, one window a channel.</summary>
/// <remarks>ADR-236: a sender past it is told to wait, and its event is one the provider sends again.</remarks>
public sealed class NotificationIngressOptions
{
    public const string SectionName = "Payments:Notifications";

    /// <summary>Requests one channel may make in a window.</summary>
    [Range(1, 100_000)]
    public int PermitLimit { get; set; } = 600;

    /// <summary>The window's length.</summary>
    [Range(1, 3600)]
    public int WindowSeconds { get; set; } = 60;
}
