using Common.TestSupport;
using Notifications.Infrastructure.Persistence;
using Notifications.TestSupport;
using Xunit;

namespace Notifications.Worker.Tests;

/// <summary>§9.5's and §8.5's purges over this service's inbox and markers.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class RetentionPurgeTests(ServiceFixture fixture)
    : RetentionPurgeTests<NotificationsWorkerFactory, Program, NotificationsDbContext>(fixture);
