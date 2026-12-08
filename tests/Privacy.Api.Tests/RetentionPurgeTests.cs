using Common.TestSupport;
using Privacy.Infrastructure.Persistence;
using Privacy.TestSupport;
using Xunit;

namespace Privacy.Api.Tests;

/// <summary>§9.5's and §8.5's purges over this service's inbox and markers.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class RetentionPurgeTests(ServiceFixture fixture)
    : RetentionPurgeTests<PrivacyApiFactory, Program, PrivacyDbContext>(fixture);
