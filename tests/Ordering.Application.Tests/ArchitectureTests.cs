using System.Reflection;
using Common.TestSupport;
using Ordering.Domain.Orders;
using NetArchTest.Rules;
using Shouldly;
using Xunit;
using TestResult = NetArchTest.Rules.TestResult;

namespace Ordering.Application.Tests;

/// <summary>§4.2's gates for this layer.</summary>
/// <remarks>
/// <c>GetReferencedAssemblies</c> sees only references the compiled code names, so a forbidden but unused
/// reference passes (§4.2).
/// </remarks>
public class ArchitectureTests
{
    [Fact]
    public void Application_references_only_what_the_dependency_table_allows()
    {
        // §4.2's second row as an allow-list; System.Collections.Immutable is emitted with no source naming it.
        // System.Diagnostics.DiagnosticSource carries OrderMetrics' Meter and instruments (§13.3).
        // System.Security.Cryptography mints a visitor's token and hashes it (ADR-350), and System.Memory says
        // whether a share link's decodes (ADR-355).
        string[] allowed =
        [
            "Common.Application",
            "Common.Contracts",
            "Common.Domain",
            "Dapper",
            "FluentValidation",
            "FluentValidation.DependencyInjectionExtensions",
            "Microsoft.Extensions.DependencyInjection.Abstractions",
            "Microsoft.Extensions.Logging.Abstractions",
            "Ordering.Domain",
            "System.Collections",
            "System.Collections.Immutable",
            "System.Data.Common",
            "System.Diagnostics.DiagnosticSource",
            "System.Linq",
            "System.Linq.Expressions",
            "System.Memory",
            "System.Runtime",
            "System.Security.Cryptography"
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

    // Also caught by the allow-list above, and kept because it names its rule in its own failure message.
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
        Assembly[] assemblies = [typeof(DependencyInjection).Assembly, typeof(Order).Assembly];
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
