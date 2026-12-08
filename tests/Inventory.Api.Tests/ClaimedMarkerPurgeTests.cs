using Common.TestSupport;
using Inventory.Infrastructure.Persistence;
using Inventory.TestSupport;
using Xunit;

namespace Inventory.Api.Tests;

/// <summary>§8.5's marker purge over this service's markers and claim store.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ClaimedMarkerPurgeTests(ServiceFixture fixture)
    : ClaimedMarkerPurgeTests<InventoryApiFactory, Program, InventoryDbContext>(fixture);
