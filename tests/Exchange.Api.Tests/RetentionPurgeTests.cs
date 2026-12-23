using Exchange.Infrastructure.Persistence;
using Exchange.TestSupport;
using Common.TestSupport;
using Xunit;

namespace Exchange.Api.Tests;

/// <summary>§9.5's and §8.5's purges over this service's inbox and markers.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class RetentionPurgeTests(ServiceFixture fixture)
    : RetentionPurgeTests<ExchangeApiFactory, Program, ExchangeDbContext>(fixture);
