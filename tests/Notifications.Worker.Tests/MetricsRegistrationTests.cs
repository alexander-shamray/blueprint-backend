using Common.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Notifications.Application;
using Notifications.Infrastructure;
using Notifications.Infrastructure.Contacts;
using Notifications.Infrastructure.Mail;
using Notifications.Infrastructure.Observability;
using Notifications.Infrastructure.Push;
using Notifications.Infrastructure.Sms;
using Notifications.TestSupport;
using ContactRegistration = Notifications.Infrastructure.Contacts.DependencyInjection;

namespace Notifications.Worker.Tests;

/// <summary>§13.6's registration rules, over a <c>ServiceCollection</c>; there are no outbox gauges (§3.2).</summary>
public sealed class MetricsRegistrationTests : MetricsRegistrationTests<MetricsInitialiser>
{
    protected override IReadOnlyCollection<Type> OwnMetrics =>
        [
            typeof(MailMetrics),
            typeof(PushMetrics),
            typeof(SmsMetrics),
            typeof(ContactMetrics),
            typeof(NotificationMetrics)
        ];

    /// <summary>The registration helpers the worker's <c>Program</c> calls, over unreachable configuration.</summary>
    protected override ServiceCollection BuildServices()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Notifications"] =
                        "Server=sql.invalid;Database=Notifications;User Id=sa;Password=not-a-real-password",
                    ["ConnectionStrings:RabbitMq"] = "amqp://guest:guest@notifications-rabbit.invalid:5672",

                    // Read eagerly by AddMailChannel; StartTls and a credential, as the environment is not Development.
                    [MailOptions.HostKey] = "notifications-relay.invalid",
                    [MailOptions.PortKey] = "587",
                    [MailOptions.FromKey] = NotificationsWorkerFactory.LocalFrom,
                    [MailOptions.SecurityKey] = "StartTls",
                    [MailOptions.UserNameKey] = "notifications",
                    [MailOptions.PasswordKey] = NotificationsWorkerFactory.NotARelayPassword,

                    // Read eagerly by AddContactSource; HTTPS because the environment below is not Development.
                    [ContactRegistration.BaseUrlKey] = "https://notifications-keycloak.invalid/",
                    [ContactRegistration.RealmKey] = "commerce"
                })
            .Build();

        ServiceCollection services = new();
        services.AddNotificationsApplication(NotificationsHost.Worker);
        services.AddNotificationsInfrastructure(configuration, NotificationsHost.Worker);
        services.AddMailChannel(configuration, new TestEnvironment());
        services.AddPushChannel(configuration, new TestEnvironment());
        services.AddSmsChannel(configuration, new TestEnvironment());
        services.AddContactSource(configuration, new TestEnvironment());

        return services;
    }
}
