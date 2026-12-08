using Catalog.Infrastructure.Persistence;
using Catalog.TestSupport;
using Common.TestSupport;
using Xunit;

namespace Catalog.Api.Tests;

/// <summary>§8.5's marker purge over this service's markers and claim store.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ClaimedMarkerPurgeTests(ServiceFixture fixture)
    : ClaimedMarkerPurgeTests<CatalogApiFactory, Program, CatalogDbContext>(fixture);
