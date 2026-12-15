using Receipts.Infrastructure.Persistence;
using Receipts.TestSupport;
using Common.TestSupport;
using Xunit;

namespace Receipts.Api.Tests;

/// <summary>§9.5's and §8.5's purges over this service's inbox and markers.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class RetentionPurgeTests(ServiceFixture fixture)
    : RetentionPurgeTests<ReceiptsApiFactory, Program, ReceiptsDbContext>(fixture);
