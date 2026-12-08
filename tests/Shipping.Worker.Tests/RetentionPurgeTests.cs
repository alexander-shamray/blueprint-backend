using Common.TestSupport;
using Shipping.Infrastructure.Persistence;
using Shipping.TestSupport;
using Xunit;

namespace Shipping.Worker.Tests;

/// <summary>§9.5's and §8.5's purges over this service's inbox and markers.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class RetentionPurgeTests(ServiceFixture fixture)
    : RetentionPurgeTests<ShippingWorkerFactory, Program, ShippingDbContext>(fixture);
