using Common.Application;
using Payments.Application.Provider;

namespace Payments.Application.Notifications.ApplyNotification;

/// <summary>Applies one event a channel reported, already authenticated by the channel's port (ADR-241).</summary>
/// <remarks>ADR-241: not keyed, because the log's row for the event is what makes a repeat change nothing.</remarks>
public sealed record ApplyNotificationCommand(string Channel, ProviderNotification Notification)
    : ICommand<Result<NotificationVerdict>>;
