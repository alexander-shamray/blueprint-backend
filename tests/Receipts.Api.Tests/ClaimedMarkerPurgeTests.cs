using Receipts.Infrastructure.Persistence;
using Receipts.TestSupport;
using Common.TestSupport;
using Xunit;

namespace Receipts.Api.Tests;

/// <summary>§8.5's marker purge over this service's markers and claim store.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class ClaimedMarkerPurgeTests(ServiceFixture fixture)
    : ClaimedMarkerPurgeTests<ReceiptsApiFactory, Program, ReceiptsDbContext>(fixture);
