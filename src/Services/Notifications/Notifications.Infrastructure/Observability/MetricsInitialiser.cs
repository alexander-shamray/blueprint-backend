using Common.Application;
using Common.Infrastructure.Messaging;
using Microsoft.Extensions.Hosting;
using Notifications.Infrastructure.Contacts;
using Notifications.Infrastructure.Mail;
using Notifications.Infrastructure.Push;
using Notifications.Infrastructure.Sms;

namespace Notifications.Infrastructure.Observability;

/// <summary>Constructs each metrics type at startup: an instrument never constructed does not exist (§13.6).</summary>
public sealed class MetricsInitialiser : IHostedService
{
    /// <summary>Resolving the parameters is the whole job; the guards are the read CS9113 asks for.</summary>
    public MetricsInitialiser(
        MessagingMetrics messaging,
        RequestMetrics requests,
        MailMetrics mail,
        PushMetrics push,
        SmsMetrics sms,
        ContactMetrics contact,
        NotificationMetrics notifications)
    {
        ArgumentNullException.ThrowIfNull(messaging);
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(mail);
        ArgumentNullException.ThrowIfNull(push);
        ArgumentNullException.ThrowIfNull(sms);
        ArgumentNullException.ThrowIfNull(contact);
        ArgumentNullException.ThrowIfNull(notifications);
    }

    // `cancellationToken`, not `ct`: CA1725 matches the interface's parameter name, and ADR-019 makes it an error.
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
