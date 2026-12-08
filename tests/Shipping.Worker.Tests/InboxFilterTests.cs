using Common.TestSupport;
using Shipping.Infrastructure.Persistence;
using Shipping.TestSupport;
using Xunit;

namespace Shipping.Worker.Tests;

/// <summary>§9.5's inbox filter over this service's table, and its <c>DbContext</c> alias.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class InboxFilterTests(ServiceFixture fixture)
    : InboxFilterTests<ShippingWorkerFactory, Program, ShippingDbContext>(fixture);
