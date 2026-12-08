using Common.TestSupport;
using Payments.Infrastructure.Persistence;
using Payments.TestSupport;
using Xunit;

namespace Payments.Api.Tests;

/// <summary>§9.5's and §8.5's purges over this service's inbox and markers.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class RetentionPurgeTests(ServiceFixture fixture)
    : RetentionPurgeTests<PaymentsApiFactory, Program, PaymentsDbContext>(fixture);
