using System.Reflection;
using Common.TestSupport;
using Notifications.Infrastructure.Persistence;

namespace Notifications.Worker.Tests;

/// <summary>The chapters' rules over this service's types and its EF model (<see cref="ChapterRules"/>).</summary>
public sealed class ChapterRuleTests : ChapterRuleTests<NotificationsDbContext>
{
    protected override IReadOnlyList<Assembly> Layers =>
        [typeof(Notifications.Application.DependencyInjection).Assembly];

    /// <summary>§4.1 gives it no Domain project, so it holds no aggregate and raises no event.</summary>
    protected override IReadOnlyCollection<RuleSubject> None =>
        [RuleSubject.DomainEvents, RuleSubject.Entities];
}
