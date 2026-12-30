using System.Reflection;
using Common.TestSupport;
using Ordering.Domain.Orders;
using Ordering.Infrastructure.Persistence;

namespace Ordering.Api.Tests;

/// <summary>The chapters' rules over this service's types and its EF model (<see cref="ChapterRules"/>).</summary>
public sealed class ChapterRuleTests : ChapterRuleTests<OrderingDbContext>
{
    protected override IReadOnlyList<Assembly> Layers =>
        [typeof(Order).Assembly, typeof(Ordering.Application.DependencyInjection).Assembly];
}
