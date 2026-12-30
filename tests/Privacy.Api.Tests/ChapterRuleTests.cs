using System.Reflection;
using Common.TestSupport;
using Privacy.Domain.ErasureRequests;
using Privacy.Infrastructure.Persistence;

namespace Privacy.Api.Tests;

/// <summary>The chapters' rules over this service's types and its EF model (<see cref="ChapterRules"/>).</summary>
public sealed class ChapterRuleTests : ChapterRuleTests<PrivacyDbContext>
{
    protected override IReadOnlyList<Assembly> Layers =>
        [typeof(ErasureRequest).Assembly, typeof(Privacy.Application.DependencyInjection).Assembly];
}
