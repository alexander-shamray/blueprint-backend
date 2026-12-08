using Catalog.Infrastructure.Persistence;
using Catalog.TestSupport;
using Common.TestSupport;
using Xunit;

namespace Catalog.Api.Tests;

/// <summary>§9.5's and §8.5's purges over this service's inbox and markers.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class RetentionPurgeTests(ServiceFixture fixture)
    : RetentionPurgeTests<CatalogApiFactory, Program, CatalogDbContext>(fixture);
