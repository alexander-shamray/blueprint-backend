using Common.TestSupport;
using Privacy.Infrastructure.Persistence;
using Privacy.TestSupport;
using Xunit;

namespace Privacy.Api.Tests;

/// <summary>§8.5's marker purge over this service's markers and claim store.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ClaimedMarkerPurgeTests(ServiceFixture fixture)
    : ClaimedMarkerPurgeTests<PrivacyApiFactory, Program, PrivacyDbContext>(fixture);
