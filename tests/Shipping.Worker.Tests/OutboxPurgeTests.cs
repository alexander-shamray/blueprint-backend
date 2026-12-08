using Common.TestSupport;
using Shipping.Infrastructure.Persistence;
using Shipping.TestSupport;
using Xunit;

namespace Shipping.Worker.Tests;

/// <summary>§9.4's purge over this service's outbox.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class OutboxPurgeTests(ServiceFixture fixture)
    : OutboxPurgeTests<ShippingWorkerFactory, Program, ShippingDbContext>(fixture);
