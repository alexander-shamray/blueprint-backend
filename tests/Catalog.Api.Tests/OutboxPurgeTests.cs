using Catalog.Infrastructure.Persistence;
using Catalog.TestSupport;
using Common.TestSupport;
using Xunit;

namespace Catalog.Api.Tests;

/// <summary>§9.4's purge over this service's outbox.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class OutboxPurgeTests(ServiceFixture fixture)
    : OutboxPurgeTests<CatalogApiFactory, Program, CatalogDbContext>(fixture);
