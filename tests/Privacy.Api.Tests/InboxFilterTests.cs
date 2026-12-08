using Common.TestSupport;
using Privacy.Infrastructure.Persistence;
using Privacy.TestSupport;
using Xunit;

namespace Privacy.Api.Tests;

/// <summary>§9.5's inbox filter over this service's table, and its <c>DbContext</c> alias.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class InboxFilterTests(ServiceFixture fixture)
    : InboxFilterTests<PrivacyApiFactory, Program, PrivacyDbContext>(fixture);
