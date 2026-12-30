using System.Reflection;
using Common.TestSupport;
using Exchange.Domain.Flows;
using Exchange.Infrastructure.Persistence;

namespace Exchange.Api.Tests;

/// <summary>The chapters' rules over this service's types and its EF model (<see cref="ChapterRules"/>).</summary>
public sealed class ChapterRuleTests : ChapterRuleTests<ExchangeDbContext>
{
    protected override IReadOnlyList<Assembly> Layers =>
        [typeof(ImportFlow).Assembly, typeof(Exchange.Application.DependencyInjection).Assembly];

    /// <summary>Its aggregates raise none, since it publishes no contract (§9.3).</summary>
    protected override IReadOnlyCollection<RuleSubject> None =>
        [RuleSubject.DomainEvents];
}
