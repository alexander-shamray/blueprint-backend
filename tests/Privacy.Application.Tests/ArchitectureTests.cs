using System.Reflection;
using Common.TestSupport;
using Privacy.Domain.ErasureRequests;
using NetArchTest.Rules;
using Shouldly;
using Xunit;
using TestResult = NetArchTest.Rules.TestResult;

namespace Privacy.Application.Tests;

/// <summary>§4.2's gates for this layer.</summary>
public class ArchitectureTests
{
    [Fact]
    public void Application_references_only_what_the_dependency_table_allows()
    {
        // §4.2's second row as an allow-list: Dapper is §6.5's read side and brings System.Data.Common, and
        // Common.Domain is here because the mapper's IDomainEvent puts it among the references.
        // Microsoft.Extensions.Options is the handler's IOptions<PrivacyOptions> (§15.4), and the Logging
        // abstractions are the handlers' ILogger, which names no request's subject (§11.7).
        string[] allowed =
        [
            "Privacy.Domain",
            "Common.Application",
            "Common.Contracts",
            "Common.Domain",
            "Dapper",
            "FluentValidation",
            "FluentValidation.DependencyInjectionExtensions",
            "Microsoft.Extensions.DependencyInjection.Abstractions",
            "Microsoft.Extensions.Logging.Abstractions",
            "Microsoft.Extensions.Options",
            "System.Collections",
            "System.Data.Common",
            "System.Linq",
            "System.Linq.Expressions",
            "System.Runtime"
        ];

        string[] unexpected =
        [
            .. typeof(DependencyInjection).Assembly
                .GetReferencedAssemblies()
                .Select(reference => reference.Name!)
                .Where(name => !allowed.Contains(name))
                .Order()
        ];

        unexpected.ShouldBeEmpty($"not on §4.2's list: {string.Join(", ", unexpected)}");
    }

    [Fact]
    public void Each_slice_holds_its_message_and_keeps_its_handler_to_itself()
    {
        IReadOnlyList<string> offenders = SliceRule.Offenders(typeof(DependencyInjection).Assembly);

        offenders.ShouldBeEmpty($"§4.2's slice rule (ADR-431): {string.Join("; ", offenders)}");
    }

    [Fact]
    public void Application_does_not_depend_on_ef_core()
    {
        TestResult result = Types
            .InAssembly(typeof(DependencyInjection).Assembly)
            .ShouldNot().HaveDependencyOn("Microsoft.EntityFrameworkCore")
            .GetResult();

        result.IsSuccessful.ShouldBeTrue(
            $"leaked: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void Application_and_domain_do_not_reference_masstransit()
    {
        // §9.3's must-not list, whose one exemption is a saga's receive endpoint and its outbox (ADR-032).
        Assembly[] assemblies = [typeof(DependencyInjection).Assembly, typeof(ErasureRequest).Assembly];
        foreach (Assembly assembly in assemblies)
        {
            Types
                .InAssembly(assembly)
                .ShouldNot().HaveDependencyOn("MassTransit")
                .GetResult().IsSuccessful
                .ShouldBeTrue(assembly.GetName().Name);
        }
    }
}
