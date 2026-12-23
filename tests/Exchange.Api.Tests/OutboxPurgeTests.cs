using Exchange.Infrastructure.Persistence;
using Exchange.TestSupport;
using Common.TestSupport;
using Xunit;

namespace Exchange.Api.Tests;

/// <summary>§9.4's purge over this service's outbox.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class OutboxPurgeTests(ServiceFixture fixture)
    : OutboxPurgeTests<ExchangeApiFactory, Program, ExchangeDbContext>(fixture);
