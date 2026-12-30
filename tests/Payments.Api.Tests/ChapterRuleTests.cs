using System.Reflection;
using Common.TestSupport;
using Payments.Domain.Intents;
using Payments.Infrastructure.Persistence;

namespace Payments.Api.Tests;

/// <summary>The chapters' rules over this service's types and its EF model (<see cref="ChapterRules"/>).</summary>
public sealed class ChapterRuleTests : ChapterRuleTests<PaymentsDbContext>
{
    protected override IReadOnlyList<Assembly> Layers =>
        [typeof(PaymentIntent).Assembly, typeof(Payments.Application.DependencyInjection).Assembly];
}
