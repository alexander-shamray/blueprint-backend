using Exchange.Infrastructure.Persistence;
using Exchange.TestSupport;
using Common.TestSupport;
using Xunit;

namespace Exchange.Api.Tests;

/// <summary>§8.5's marker purge over this service's markers and claim store.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ClaimedMarkerPurgeTests(ServiceFixture fixture)
    : ClaimedMarkerPurgeTests<ExchangeApiFactory, Program, ExchangeDbContext>(fixture);
