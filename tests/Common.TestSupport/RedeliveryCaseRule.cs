using System.Reflection;
using Common.Infrastructure.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Xunit.v3;

namespace Common.TestSupport;

/// <summary>Marks a test that delivers <see cref="Message"/> again after deleting its inbox row (§9.5).</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class UnrecordedRedeliveryAttribute(Type message) : Attribute
{
    /// <summary>The command's message type, as <c>CommandConsumer&lt;TMessage, TCommand&gt;</c> names it.</summary>
    public Type Message { get; } = message;
}

/// <summary>One test marked <see cref="UnrecordedRedeliveryAttribute"/>, and whether it runs.</summary>
public sealed record RedeliveryCase(string Test, Type Message, bool Runs);

/// <summary>§9.5's condition for a command: each one a host consumes has a test that delivers it unrecorded.</summary>
/// <remarks>
/// The filter records a command after its transaction commits, so a crash between the two is a redelivery no inbox
/// drops and only the handler can absorb; this is what holds the handlers to it (§9.5, §12.8).
/// </remarks>
public static class RedeliveryCaseRule
{
    /// <summary>The message each <c>CommandConsumer&lt;,&gt;</c> the host's composition registers consumes.</summary>
    public static IReadOnlyList<Type> Commands(IEnumerable<ServiceDescriptor> composition, Assembly host) =>
    [
        .. ConsumerCallRule.Consumers(composition, host)
            .Where(consumer => consumer.IsGenericType &&
                consumer.GetGenericTypeDefinition() == typeof(CommandConsumer<,>))
            .Select(consumer => consumer.GetGenericArguments()[0])
            .Distinct()
            .OrderBy(message => message.Name, StringComparer.Ordinal)
    ];

    /// <summary>Every marked method in <paramref name="tests"/>, one case per mark.</summary>
    public static IReadOnlyList<RedeliveryCase> Cases(Assembly tests) =>
    [
        .. tests
            .GetTypes()
            .SelectMany(type => type.GetMethods(
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static |
                BindingFlags.DeclaredOnly))
            .SelectMany(method => method
                .GetCustomAttributes<UnrecordedRedeliveryAttribute>()
                .Select(mark => new RedeliveryCase(
                    $"{method.DeclaringType!.Name}.{method.Name}",
                    mark.Message,
                    // A skipped, explicit-only or unattributed method is a mark no default run tests.
                    method
                        .GetCustomAttributes()
                        .OfType<IFactAttribute>()
                        .Any(fact => fact.Skip is null && !fact.Explicit))))
            .OrderBy(@case => @case.Test, StringComparer.Ordinal)
    ];

    /// <summary>Every command with no running case, and every case that names no command.</summary>
    public static IReadOnlyList<string> Offenders(IEnumerable<Type> commands, IEnumerable<RedeliveryCase> cases)
    {
        Type[] consumed = [.. commands];
        RedeliveryCase[] marked = [.. cases];
        List<string> offenders = [];

        foreach (Type command in consumed)
        {
            if (!marked.Any(@case => @case.Message == command && @case.Runs))
            {
                offenders.Add(
                    $"{command.Name} is consumed through CommandConsumer and no running test delivers it again " +
                    "with its inbox row deleted: §9.5 leaves that redelivery to its handler");
            }
        }

        foreach (RedeliveryCase @case in marked)
        {
            if (!consumed.Contains(@case.Message))
                offenders.Add($"{@case.Test} redelivers {@case.Message.Name}, which this host consumes as no command");

            if (!@case.Runs)
                offenders.Add($"{@case.Test} is marked but is not a test that runs");
        }

        return offenders;
    }
}
