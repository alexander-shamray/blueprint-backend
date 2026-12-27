using Payments.Application.Provider;
using Payments.Domain.Intents;
using Payments.Domain.Orders;
using Shouldly;
using Xunit;

namespace Payments.Application.Tests;

public class StartResultTests
{
    [Fact]
    public void The_keys_are_the_order_and_differ_between_the_two_acts()
    {
        // Spelt out: the provider replays its first answer for a key, so a key that renders differently is a
        // second authorisation for an order in flight.
        Guid order = Guid.Parse("7d1f3c0a-5b1e-4c58-9a51-2f6f1f0c9b11");

        string authorise = new StartRequest(
            PaymentIntentId.First(new OrderId(order)).Key,
            order,
            Guid.CreateVersion7(),
            1m,
            "EUR").IdempotencyKey;
        string @void = new VoidRequest(PaymentIntentId.First(new OrderId(order)).Key, "psp_x").IdempotencyKey;

        authorise.ShouldBe("start:7d1f3c0a-5b1e-4c58-9a51-2f6f1f0c9b11");
        @void.ShouldBe("void:7d1f3c0a-5b1e-4c58-9a51-2f6f1f0c9b11");
        authorise.ShouldNotBe(@void, "a void replayed under the authorisation's key would return the authorisation");
    }

    [Fact]
    public void A_late_payments_void_and_refund_replay_neither_the_first_void_nor_the_one_step_refund()
    {
        // ADR-255: the cancellation already spent the order's void key on this reference.
        Guid order = Guid.Parse("7d1f3c0a-5b1e-4c58-9a51-2f6f1f0c9b11");

        new VoidRequest(PaymentIntentId.First(new OrderId(order)).Key, "psp_x", AfterCancellation: true).IdempotencyKey
            .ShouldBe("void-late:7d1f3c0a-5b1e-4c58-9a51-2f6f1f0c9b11");

        Guid late = RefundRequest.LateRefundId(order);
        late.ShouldBe(RefundRequest.LateRefundId(order), "the same on every retry");
        late.ShouldNotBe(order);
        late.ShouldNotBe(RefundRequest.OneStepRefundId(order));
    }

    [Fact]
    public void A_cancelled_orders_refund_of_a_capture_replays_no_other_refund_of_the_order()
    {
        // ADR-257: a third mask over the order's id.
        Guid order = Guid.Parse("7d1f3c0a-5b1e-4c58-9a51-2f6f1f0c9b11");

        Guid cancellation = RefundRequest.CancellationRefundId(order);
        cancellation.ShouldBe(RefundRequest.CancellationRefundId(order), "the same on every retry");
        cancellation.ShouldNotBe(order);
        cancellation.ShouldNotBe(RefundRequest.OneStepRefundId(order));
        cancellation.ShouldNotBe(RefundRequest.LateRefundId(order));
        cancellation.ShouldNotBe(RefundRequest.CancellationRefundId(Guid.CreateVersion7()));
    }

    [Fact]
    public void An_action_required_answer_prints_without_its_payload()
    {
        // A record prints its members, and a record that holds one prints it too: a log line or an exception
        // message built from either would carry a bearer value (ADR-235).
        ProviderAction action = new(ProviderAction.Redirect, "https://pay.invalid/secret-path");
        StartResult answer = new StartResult.ActionRequired("psp_1", action, DateTimeOffset.UnixEpoch);

        action.ToString().ShouldNotContain("secret-path");
        answer.ToString().ShouldNotContain("secret-path");
        answer.ToString().ShouldContain("psp_1");
    }

    [Fact]
    public void The_five_results_are_the_only_five()
    {
        // Every type in the assembly, public or not: a record's copy
        // constructor is protected, so a nested type is not the only one
        // that could derive, and GetNestedTypes() alone reads public ones.
        typeof(StartResult).Assembly
            .GetTypes()
            .Where(t => t.IsSubclassOf(typeof(StartResult)))
            .Select(t => t.Name)
            .ShouldBe(
                ["Authorised", "Captured", "Declined", "ActionRequired", "OnDelivery"],
                ignoreOrder: true,
                "a transient fault is an exception, so it can never reach the saga as a decline");
    }
}
