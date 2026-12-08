using Common.TestSupport;
using Payments.Infrastructure.Persistence;
using Payments.TestSupport;
using Xunit;

namespace Payments.Api.Tests;

/// <summary>§9.4's purge over this service's outbox.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class OutboxPurgeTests(ServiceFixture fixture)
    : OutboxPurgeTests<PaymentsApiFactory, Program, PaymentsDbContext>(fixture);
