using Receipts.Infrastructure.Persistence;
using Receipts.TestSupport;
using Common.TestSupport;
using Xunit;

namespace Receipts.Api.Tests;

/// <summary>§9.5's inbox filter over this service's table, and its <c>DbContext</c> alias.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class InboxFilterTests(ServiceFixture fixture)
    : InboxFilterTests<ReceiptsApiFactory, Program, ReceiptsDbContext>(fixture);
