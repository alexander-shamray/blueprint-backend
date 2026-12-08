using Common.TestSupport;
using Notifications.Infrastructure.Persistence;
using Notifications.TestSupport;
using Xunit;

namespace Notifications.Worker.Tests;

/// <summary>§9.5's inbox filter over this service's table, and its <c>DbContext</c> alias.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class InboxFilterTests(ServiceFixture fixture)
    : InboxFilterTests<NotificationsWorkerFactory, Program, NotificationsDbContext>(fixture);
