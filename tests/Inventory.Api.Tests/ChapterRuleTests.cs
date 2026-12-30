using System.Reflection;
using Common.TestSupport;
using Inventory.Domain.Stock;
using Inventory.Infrastructure.Persistence;

namespace Inventory.Api.Tests;

/// <summary>The chapters' rules over this service's types and its EF model (<see cref="ChapterRules"/>).</summary>
public sealed class ChapterRuleTests : ChapterRuleTests<InventoryDbContext>
{
    protected override IReadOnlyList<Assembly> Layers =>
        [typeof(StockItem).Assembly, typeof(Inventory.Application.DependencyInjection).Assembly];
}
