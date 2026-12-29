using System.Reflection;
using Common.Application;
using Common.TestSupport;
using Payments.Application.Intents.CapturePayment;
using Payments.Application.Provider;
using Payments.Domain.Intents;
using NetArchTest.Rules;
using Shouldly;
using Xunit;
using TestResult = NetArchTest.Rules.TestResult;

namespace Payments.Application.Tests;

/// <summary>§4.2's gates for this layer.</summary>
public class ArchitectureTests
{
    [Fact]
    public void Application_references_only_what_the_dependency_table_allows()
    {
        // §4.2's second row as an allow-list: Dapper is §6.5's read side and brings System.Data.Common, and
        // Common.Domain is here because the mapper's IDomainEvent puts it among the references.
        // System.Diagnostics.DiagnosticSource carries CaptureMetrics' Meter and Counter<T> (§13.3).
        // System.Security.Cryptography carries the HMAC an amendment's refund id is derived by (ADR-325).
        string[] allowed =
        [
            "Payments.Domain",
            "Common.Application",
            "Common.Contracts",
            "Common.Domain",
            "Dapper",
            "FluentValidation",
            "FluentValidation.DependencyInjectionExtensions",
            "Microsoft.Extensions.DependencyInjection.Abstractions",
            "Microsoft.Extensions.Logging.Abstractions",
            "System.Collections",
            "System.Data.Common",
            "System.Diagnostics.DiagnosticSource",
            "System.Linq",
            "System.Linq.Expressions",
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

    // Subsumed by the allow-list above and kept, because each names its rule in its own failure message.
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
    public void The_provider_port_has_no_dependency_on_the_domain()
    {
        // The port is the seam an adapter outside this service is written against, so it carries primitives only.
        PredicateList port = Types
            .InAssembly(typeof(IPaymentProvider).Assembly)
            .That().ResideInNamespace(typeof(IPaymentProvider).Namespace!);

        port.GetTypes().ShouldNotBeEmpty("a rule over no types holds nothing");
        TestResult result = port.ShouldNot().HaveDependencyOn("Payments.Domain").GetResult();

        result.IsSuccessful.ShouldBeTrue(
            $"leaked: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void A_command_that_spans_units_of_work_has_a_handler_that_holds_no_repository()
    {
        // No unit is open around such a handler (§6.3), so a repository in its hands would read and write outside
        // one; it is given the dispatcher, and the units are its commands'.
        Type[] spanning = typeof(DependencyInjection).Assembly
            .GetTypes()
            .Where(t => typeof(ISpansUnitsOfWork).IsAssignableFrom(t) && !t.IsAbstract)
            .ToArray();

        spanning.ShouldNotBeEmpty("a rule over no types holds nothing");

        foreach (Type command in spanning)
        {
            Type handler = typeof(DependencyInjection).Assembly
                .GetTypes()
                .Single(t => t.GetInterfaces().Any(i =>
                    i.IsGenericType &&
                    i.GetGenericTypeDefinition() == typeof(ICommandHandler<,>) &&
                    i.GetGenericArguments()[0] == command));

            string[] held = handler
                .GetConstructors()
                .SelectMany(c => c.GetParameters())
                .Select(p => p.ParameterType)
                .Where(t =>
                    t != typeof(IDispatcher) &&
                    t != typeof(IPaymentChannels) &&
                    t != typeof(CaptureMetrics))
                .Select(t => t.Name)
                .ToArray();

            // An allow-list, since anything that reads or writes would do so with no unit open, whatever its name.
            held.ShouldBeEmpty($"{handler.Name} runs with no unit of work open");
        }
    }

    [Fact]
    public void Application_and_domain_do_not_reference_masstransit()
    {
        // §9.3's must-not list, whose one exemption is a saga's receive endpoint and its outbox (ADR-032).
        Assembly[] assemblies = [typeof(DependencyInjection).Assembly, typeof(PaymentIntent).Assembly];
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
