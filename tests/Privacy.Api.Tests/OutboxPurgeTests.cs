using Common.TestSupport;
using Privacy.Infrastructure.Persistence;
using Privacy.TestSupport;
using Xunit;

namespace Privacy.Api.Tests;

/// <summary>§9.4's purge over this service's outbox.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class OutboxPurgeTests(ServiceFixture fixture)
    : OutboxPurgeTests<PrivacyApiFactory, Program, PrivacyDbContext>(fixture);
