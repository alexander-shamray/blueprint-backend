using Common.TestSupport;
using Ordering.Infrastructure.Persistence;
using Ordering.TestSupport;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>§9.4's purge over this service's outbox.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class OutboxPurgeTests(ServiceFixture fixture)
    : OutboxPurgeTests<OrderingApiFactory, Program, OrderingDbContext>(fixture);
