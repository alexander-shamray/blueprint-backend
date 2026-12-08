using Common.TestSupport;
using Inventory.Infrastructure.Persistence;
using Inventory.TestSupport;
using Xunit;

namespace Inventory.Api.Tests;

/// <summary>§9.4's purge over this service's outbox.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class OutboxPurgeTests(ServiceFixture fixture)
    : OutboxPurgeTests<InventoryApiFactory, Program, InventoryDbContext>(fixture);
