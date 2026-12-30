using System.Reflection;
using Common.TestSupport;
using Shipping.Domain.Shipments;
using Shipping.Infrastructure.Persistence;

namespace Shipping.Worker.Tests;

/// <summary>The chapters' rules over this service's types and its EF model (<see cref="ChapterRules"/>).</summary>
public sealed class ChapterRuleTests : ChapterRuleTests<ShippingDbContext>
{
    protected override IReadOnlyList<Assembly> Layers =>
        [typeof(Shipment).Assembly, typeof(Shipping.Application.DependencyInjection).Assembly];

    /// <summary>It is a worker, and answers no query.</summary>
    protected override IReadOnlyCollection<RuleSubject> None =>
        [RuleSubject.QueryHandlers];
}
