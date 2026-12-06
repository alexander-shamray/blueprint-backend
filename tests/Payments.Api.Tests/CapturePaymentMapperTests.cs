using Common.Application;
using Common.Contracts.Payments.V1;
using Payments.Application.Intents.CapturePayment;
using Payments.Infrastructure.Messaging;
using Shouldly;
using Xunit;

namespace Payments.Api.Tests;

/// <summary>§9.4's wire-to-command boundary for ADR-257's accepted command; each refusal is the mapper's own.</summary>
public sealed class CapturePaymentMapperTests
{
    [Theory]
    [InlineData(-1, "EUR")]
    [InlineData(1.001, "EUR")]
    [InlineData(1e15, "EUR")]
    [InlineData(1500.5, "JPY")]
    [InlineData(1, "")]
    [InlineData(1, "EU")]
    [InlineData(1, "eur")]
    public void A_contract_no_capture_could_be_made_from_is_refused_before_the_handler(decimal amount, string currency)
    {
        Should.Throw<ContractMappingException>(() =>
            new CapturePaymentMapper().Map(new CapturePayment(Guid.CreateVersion7(), amount, currency)));
    }

    [Fact]
    public void An_empty_order_id_is_refused()
    {
        Should.Throw<ContractMappingException>(() =>
            new CapturePaymentMapper().Map(new CapturePayment(Guid.Empty, 42.10m, "EUR")));
    }

    [Theory]
    [InlineData(40.00, "EUR")]
    [InlineData(1.234, "KWD")]
    [InlineData(0, "EUR")]
    public void A_well_formed_contract_maps_field_for_field(decimal amount, string currency)
    {
        Guid order = Guid.CreateVersion7();

        new CapturePaymentMapper()
            .Map(new CapturePayment(order, amount, currency))
            .ShouldBe(new CapturePaymentCommand(order, amount, currency));
    }
}
