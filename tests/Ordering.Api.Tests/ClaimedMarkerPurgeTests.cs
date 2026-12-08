using Common.TestSupport;
using Ordering.Infrastructure.Persistence;
using Ordering.TestSupport;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>§8.5's marker purge over this service's markers and claim store.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ClaimedMarkerPurgeTests(ServiceFixture fixture)
    : ClaimedMarkerPurgeTests<OrderingApiFactory, Program, OrderingDbContext>(fixture);
