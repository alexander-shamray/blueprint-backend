using Common.Application;
using Common.Contracts.Payments.V1;
using Payments.Application.Intents.AuthoriseSupplement;
using Payments.Infrastructure.Messaging;
using Shouldly;
using Xunit;

namespace Payments.Api.Tests;

/// <summary>§9.4's wire-to-command boundary for ADR-372's accepted command.</summary>
public sealed class AuthoriseSupplementaryPaymentMapperTests
{
    private static readonly Guid Order = Guid.CreateVersion7();

    [Theory]
    [InlineData(0, 5.20, "EUR")]
    [InlineData(-1, 5.20, "EUR")]
    [InlineData(1, 0, "EUR")]
    [InlineData(1, -1, "EUR")]
    [InlineData(1, 1.001, "EUR")]
    [InlineData(1, 1e15, "EUR")]
    [InlineData(1, 1, "eur")]
    [InlineData(1, 1, "")]
    public void A_contract_no_acceptance_could_have_produced_is_refused(int sequence, decimal amount, string currency)
    {
        Should.Throw<ContractMappingException>(() =>
            new AuthoriseSupplementaryPaymentMapper().Map(
                new AuthoriseSupplementaryPayment(Order, sequence, amount, currency)));
    }

    [Fact]
    public void An_empty_order_id_is_refused_rather_than_waited_for()
    {
        Should.Throw<ContractMappingException>(() =>
            new AuthoriseSupplementaryPaymentMapper().Map(
                new AuthoriseSupplementaryPayment(Guid.Empty, 1, 5.20m, "EUR")));
    }

    [Fact]
    public void A_well_formed_contract_maps_field_for_field()
    {
        new AuthoriseSupplementaryPaymentMapper()
            .Map(new AuthoriseSupplementaryPayment(Order, 2, 5.20m, "EUR"))
            .ShouldBe(new AuthoriseSupplementCommand(Order, 2, 5.20m, "EUR"));
    }
}
