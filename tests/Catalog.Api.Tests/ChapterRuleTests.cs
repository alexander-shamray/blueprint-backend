using System.Reflection;
using Catalog.Domain.Products;
using Catalog.Infrastructure.Persistence;
using Common.TestSupport;

namespace Catalog.Api.Tests;

/// <summary>The chapters' rules over this service's types and its EF model (<see cref="ChapterRules"/>).</summary>
public sealed class ChapterRuleTests : ChapterRuleTests<CatalogDbContext>
{
    protected override IReadOnlyList<Assembly> Layers =>
        [typeof(Product).Assembly, typeof(Catalog.Application.DependencyInjection).Assembly];
}
