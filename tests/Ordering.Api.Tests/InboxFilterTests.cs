using Common.TestSupport;
using Ordering.Infrastructure.Persistence;
using Ordering.TestSupport;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>§9.5's inbox filter over this service's table, and its <c>DbContext</c> alias.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class InboxFilterTests(ServiceFixture fixture)
    : InboxFilterTests<OrderingApiFactory, Program, OrderingDbContext>(fixture);
