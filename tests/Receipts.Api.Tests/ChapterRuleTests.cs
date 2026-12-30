using System.Reflection;
using Common.TestSupport;
using Receipts.Domain.Orders;
using Receipts.Infrastructure.Persistence;

namespace Receipts.Api.Tests;

/// <summary>The chapters' rules over this service's types and its EF model (<see cref="ChapterRules"/>).</summary>
public sealed class ChapterRuleTests : ChapterRuleTests<ReceiptsDbContext>
{
    protected override IReadOnlyList<Assembly> Layers =>
        [typeof(OrderRecord).Assembly, typeof(Receipts.Application.DependencyInjection).Assembly];
}
