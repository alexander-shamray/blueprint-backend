using Common.Application;
using Common.Contracts.Payments.V1;
using Payments.Application.Refunds.RefundPayment;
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
