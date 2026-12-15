using Receipts.Infrastructure.Persistence;
using Receipts.TestSupport;
using Common.TestSupport;
using Xunit;

namespace Receipts.Api.Tests;

/// <summary>§9.4's purge over this service's outbox.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class OutboxPurgeTests(ServiceFixture fixture)
    : OutboxPurgeTests<ReceiptsApiFactory, Program, ReceiptsDbContext>(fixture);
