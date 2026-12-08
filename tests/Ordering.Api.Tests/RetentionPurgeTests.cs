using Common.TestSupport;
using Ordering.Infrastructure.Persistence;
using Ordering.TestSupport;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>§9.5's and §8.5's purges over this service's inbox and markers.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class RetentionPurgeTests(ServiceFixture fixture)
    : RetentionPurgeTests<OrderingApiFactory, Program, OrderingDbContext>(fixture);
