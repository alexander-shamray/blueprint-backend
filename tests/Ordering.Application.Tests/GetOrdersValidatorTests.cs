using FluentValidation.Results;
using Ordering.Application.Orders.GetOrders;
using Ordering.Domain.Orders;
using Shouldly;
using Xunit;

namespace Ordering.Application.Tests;

/// <summary>ADR-274's closed set of statuses, refused on its field.</summary>
public class GetOrdersValidatorTests
{
    private static readonly GetOrdersValidator Validator = new();

    private static ValidationResult Validate(string? status) =>
        Validator.Validate(new GetOrdersQuery(Cursor: null, Limit: 20, status));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(nameof(OrderStatus.AwaitingPayment))]
    [InlineData(nameof(OrderStatus.Cancelled))]
    public void A_status_the_order_has_is_valid_and_an_empty_one_is_no_filter(string? status)
    {
        Validate(status).IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData("Lost")]
    [InlineData("cancelled")]
    [InlineData("2")]
    public void Anything_else_is_refused_on_its_field(string status)
    {
        Validate(status).Errors.ShouldHaveSingleItem().PropertyName.ShouldBe(nameof(GetOrdersQuery.Status));
    }
}
