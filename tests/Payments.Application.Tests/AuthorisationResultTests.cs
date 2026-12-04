using Payments.Application.Provider;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

public class AuthorisationResultTests
{
    [Fact]
    public void The_keys_are_the_order_and_differ_between_the_two_acts()
    {
        // Spelt out: the provider replays its first answer for a key, so a key that renders differently is a
        // second authorisation for an order in flight.
        Guid order = Guid.Parse("7d1f3c0a-5b1e-4c58-9a51-2f6f1f0c9b11");

        string authorise = new AuthorisationRequest(order, Guid.CreateVersion7(), 1m, "EUR").IdempotencyKey;
        string @void = new VoidRequest(order, "psp_x").IdempotencyKey;

        authorise.ShouldBe("authorise:7d1f3c0a-5b1e-4c58-9a51-2f6f1f0c9b11");
        @void.ShouldBe("void:7d1f3c0a-5b1e-4c58-9a51-2f6f1f0c9b11");
        authorise.ShouldNotBe(@void, "a void replayed under the authorisation's key would return the authorisation");
    }

    [Fact]
    public void The_two_results_are_the_only_two()
    {
        // Every type in the assembly, public or not: a record's copy
        // constructor is protected, so a nested type is not the only one
        // that could derive, and GetNestedTypes() alone reads public ones.
        typeof(AuthorisationResult).Assembly
            .GetTypes()
            .Where(t => t.IsSubclassOf(typeof(AuthorisationResult)))
            .Select(t => t.Name)
            .ShouldBe(
                ["Authorised", "Declined"],
                ignoreOrder: true,
                "a transient fault is an exception, so it can never reach the saga as a decline");
    }
}
