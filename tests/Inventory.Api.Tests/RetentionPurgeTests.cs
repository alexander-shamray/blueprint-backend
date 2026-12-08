using Common.TestSupport;
using Inventory.Infrastructure.Persistence;
using Inventory.TestSupport;
using Xunit;

namespace Inventory.Api.Tests;

/// <summary>§9.5's and §8.5's purges over this service's inbox and markers.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class RetentionPurgeTests(ServiceFixture fixture)
    : RetentionPurgeTests<InventoryApiFactory, Program, InventoryDbContext>(fixture);
