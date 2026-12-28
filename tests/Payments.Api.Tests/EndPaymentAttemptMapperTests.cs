using Common.Application;
using Common.Contracts.Payments.V1;
using Payments.Application.Intents.EndAttempt;
using Payments.Infrastructure.Messaging;
using Shouldly;
using Xunit;

namespace Payments.Api.Tests;

/// <summary>§9.4's wire-to-command boundary for the end of an attempt.</summary>
public sealed class EndPaymentAttemptMapperTests
{
    private static readonly Guid Order = Guid.CreateVersion7();

    [Fact]
    public void An_empty_order_id_is_refused_rather_than_waited_for()
    {
        Should.Throw<ContractMappingException>(() =>
            new EndPaymentAttemptMapper().Map(new EndPaymentAttempt(Guid.Empty, 1)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void An_attempt_below_one_is_refused(int attempt)
    {
        Should.Throw<ContractMappingException>(() =>
            new EndPaymentAttemptMapper().Map(new EndPaymentAttempt(Order, attempt)));
    }

    [Fact]
    public void A_well_formed_contract_maps_field_for_field()
    {
        new EndPaymentAttemptMapper()
            .Map(new EndPaymentAttempt(Order, 2))
            .ShouldBe(new EndPaymentAttemptCommand(Order, 2));
    }
}
