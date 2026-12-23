using Common.Application;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Payments.V1;
using Payments.Application.Refunds.RefundPayment;
using Payments.Domain.Refunds;
using Payments.Infrastructure.Messaging;
using Shouldly;
using Xunit;

namespace Payments.Api.Tests;

/// <summary>§9.4's wire-to-command boundary for ADR-258's accepted command; each refusal is the mapper's own.</summary>
public sealed class RefundPaymentMapperTests
{
    private static readonly Guid Order = Guid.CreateVersion7();
    private static readonly Guid Refund = Guid.CreateVersion7();

    [Theory]
    [InlineData(0, "EUR", "goodwill")]
    [InlineData(-1, "EUR", "goodwill")]
    [InlineData(1.001, "EUR", "goodwill")]
    [InlineData(1e15, "EUR", "goodwill")]
    [InlineData(1500.5, "JPY", "goodwill")]
    [InlineData(1, "", "goodwill")]
    [InlineData(1, "EU", "goodwill")]
    [InlineData(1, "eur", "goodwill")]
    [InlineData(1, "EUR", "")]
    [InlineData(1, "EUR", " ")]
    [InlineData(1, "EUR", "line\nbreak")]
    public void A_contract_no_refund_could_be_made_from_is_refused_before_the_handler(
        decimal amount,
        string currency,
        string reason)
    {
        Should.Throw<ContractMappingException>(() =>
            new RefundPaymentMapper().Map(new RefundPayment(Order, Refund, amount, currency, reason)));
    }

    [Fact]
    public void A_reason_longer_than_a_providers_code_may_be_is_refused()
    {
        Should.Throw<ContractMappingException>(() =>
            new RefundPaymentMapper().Map(new RefundPayment(Order, Refund, 1m, "EUR", new string('x', 101))));
    }

    [Fact]
    public void An_empty_order_or_refund_id_is_refused()
    {
        Should.Throw<ContractMappingException>(() =>
            new RefundPaymentMapper().Map(new RefundPayment(Guid.Empty, Refund, 42.10m, "EUR", "goodwill")));
        Should.Throw<ContractMappingException>(() =>
            new RefundPaymentMapper().Map(new RefundPayment(Order, Guid.Empty, 42.10m, "EUR", "goodwill")));
    }

    [Theory]
    [InlineData(40.00, "EUR")]
    [InlineData(1.234, "KWD")]
    [InlineData(0.01, "EUR")]
    public void A_well_formed_contract_maps_field_for_field(decimal amount, string currency)
    {
        new RefundPaymentMapper()
            .Map(new RefundPayment(Order, Refund, amount, currency, "goods_returned"))
            .ShouldBe(new RefundPaymentCommand(Order, Refund, amount, currency, "goods_returned"));
    }

    [Fact]
    public void The_payment_a_refund_returns_is_the_first_unless_it_names_another()
    {
        RefundPayment refund = new(Order, Refund, 1m, "EUR", "goodwill");

        new RefundPaymentMapper().Map(refund).Sequence.ShouldBe(0);
        new RefundPaymentMapper().Map(refund with { Sequence = 2 }).Sequence.ShouldBe(2);
        Should.Throw<ContractMappingException>(() => new RefundPaymentMapper().Map(refund with { Sequence = -1 }));
    }

    public static TheoryData<string, RefundedLine?[]> LinesNoRefundHas => new()
    {
        { "a null line", [null] },
        { "no line id", [new RefundedLine(Guid.Empty, 1m, 1m)] },
        { "no quantity", [new RefundedLine(Order, 0m, 1m)] },
        { "a quantity finer than the column", [new RefundedLine(Order, 0.0001m, 1m)] },
        { "a quantity past the column", [new RefundedLine(Order, 1e15m, 1m)] },
        { "an amount below nothing", [new RefundedLine(Order, 1m, -0.01m)] },
        { "an amount finer than the currency", [new RefundedLine(Order, 1m, 0.001m)] },
        { "a line named twice", [new RefundedLine(Order, 1m, 1m), new RefundedLine(Order, 2m, 1m)] },
        { "more than the refund", [new RefundedLine(Order, 1m, 6m), new RefundedLine(Refund, 1m, 4.01m)] },
        {
            "more lines than an order has",
            [.. Enumerable.Range(0, OrderLimits.MaxLines + 1).Select(_ => new RefundedLine(Guid.NewGuid(), 1m, 0m))]
        }
    };

    [Theory]
    [MemberData(nameof(LinesNoRefundHas), DisableDiscoveryEnumeration = true)]
    public void Lines_no_refund_could_have_are_refused_on_both_wires(string why, RefundedLine?[] lines)
    {
        Should.Throw<ContractMappingException>(
            () => new RefundPaymentMapper().Map(new RefundPayment(Order, Refund, 10m, "EUR", "x") { Lines = lines! }),
            why);

        RefundLine[] asked = [.. lines.Select(l => l is null ? null! : new RefundLine(l.LineId, l.Quantity, l.Amount))];
        new RefundPaymentValidator()
            .Validate(new RefundPaymentCommand(Order, Refund, 10m, "EUR", "x", asked))
            .IsValid.ShouldBeFalse(why);
    }

    [Fact]
    public void Lines_that_come_to_no_more_than_the_refund_are_passed_on_as_named()
    {
        // Less than the refund, since a charge may go back beside the goods; and a line may be given away.
        RefundPayment message = new(Order, Refund, 10m, "EUR", "goods_returned")
        {
            Lines = [new RefundedLine(Order, 1.25m, 9m), new RefundedLine(Refund, 1m, 0m)]
        };

        RefundPaymentCommand command = new RefundPaymentMapper().Map(message);

        command.Lines.ShouldBe([new RefundLine(Order, 1.25m, 9m), new RefundLine(Refund, 1m, 0m)]);
        new RefundPaymentValidator().Validate(command).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void The_routes_validator_refuses_what_the_mapper_refuses()
    {
        // ADR-258: one set of rules for both wires, so neither admits what the other turns away.
        RefundPaymentValidator validator = new();

        validator.Validate(new RefundPaymentCommand(Order, Refund, 0m, "EUR", "goodwill")).IsValid.ShouldBeFalse();
        validator.Validate(new RefundPaymentCommand(Order, Refund, 1m, "eur", "goodwill")).IsValid.ShouldBeFalse();
        validator.Validate(new RefundPaymentCommand(Order, Refund, 1m, "EUR", "")).IsValid.ShouldBeFalse();
        validator.Validate(new RefundPaymentCommand(Order, Guid.Empty, 1m, "EUR", "goodwill")).IsValid.ShouldBeFalse();
        validator.Validate(new RefundPaymentCommand(Order, Refund, 0.01m, "EUR", "goodwill")).IsValid.ShouldBeTrue();
    }
}
