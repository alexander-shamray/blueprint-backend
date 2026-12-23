using Exchange.Infrastructure.Persistence;
using Exchange.TestSupport;
using Common.TestSupport;
using Xunit;

namespace Exchange.Api.Tests;

/// <summary>§9.5's inbox filter over this service's table, and its <c>DbContext</c> alias.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class InboxFilterTests(ServiceFixture fixture)
    : InboxFilterTests<ExchangeApiFactory, Program, ExchangeDbContext>(fixture);
