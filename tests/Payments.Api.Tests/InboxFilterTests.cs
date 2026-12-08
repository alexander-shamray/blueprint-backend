using Common.TestSupport;
using Payments.Infrastructure.Persistence;
using Payments.TestSupport;
using Xunit;

namespace Payments.Api.Tests;

/// <summary>§9.5's inbox filter over this service's table, and its <c>DbContext</c> alias.</summary>
[Collection(nameof(IntegrationCollection))]
public sealed class InboxFilterTests(ServiceFixture fixture)
    : InboxFilterTests<PaymentsApiFactory, Program, PaymentsDbContext>(fixture);
