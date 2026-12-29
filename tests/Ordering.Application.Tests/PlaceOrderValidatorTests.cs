using System.Globalization;
using Common.Contracts.Ordering.V1;
using Common.Contracts.Payments.V1;
using FluentValidation.Results;
using Ordering.Application.Orders.PlaceOrder;
using Ordering.Domain.Common;
using Shouldly;
using Xunit;

namespace Ordering.Application.Tests;

/// <summary>§6.4's validator, which decides only the request's shape, so it needs no container (§5.7).</summary>
public class PlaceOrderValidatorTests
{
    private static readonly PlaceOrderValidator Validator = new();

    private static readonly Guid Product = Guid.CreateVersion7();

    private static readonly Guid OtherProduct = Guid.CreateVersion7();

    private static AddressDto AnAddress() =>
        new("1 Test Street", null, "Almaty", "050000", "KZ");

    private static PlaceOrderCommand WithItems(int count) =>
        new(
            Guid.CreateVersion7(),
            [.. Enumerable.Range(0, count).Select(_ => new PlaceOrderItem(Guid.CreateVersion7(), 1))],
            AnAddress(),
            "EUR");

    [Fact]
    public void A_product_is_filled_from_one_location_and_a_named_one_has_an_identifier()
    {
        var near = Guid.CreateVersion7();
        PlaceOrderItem[][] refused =
        [
            [new(Product, 1, near), new(Product, 1, Guid.CreateVersion7())],
            [new(Product, 1, near), new(Product, 1)],
            [new(Product, 1, Guid.Empty)]
        ];
        foreach (PlaceOrderItem[] items in refused)
            Validator.Validate(WithItems(1) with { Items = items }).IsValid.ShouldBeFalse();

        PlaceOrderItem[] across =
            [new(Product, 1, near), new(Product, 1, near), new(OtherProduct, 1, Guid.CreateVersion7())];
        Validator.Validate(WithItems(1) with { Items = across })
            .IsValid.ShouldBeTrue("an order may span locations where a product may not");
    }

    [Fact]
    public void An_order_at_the_item_ceiling_is_accepted()
    {
        Validator.Validate(WithItems(OrderLimits.MaxLines)).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void An_order_past_the_item_ceiling_is_a_validation_failure()
    {
        // ProjectedPriceReader binds a SQL parameter per product id, so the ceiling keeps a 400 from being a 500.
        ValidationResult result = Validator.Validate(WithItems(OrderLimits.MaxLines + 1));

        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(e => e.PropertyName == nameof(PlaceOrderCommand.Items));
    }

    [Fact]
    public void A_list_past_its_ceiling_is_one_failure_whatever_it_holds()
    {
        PlaceOrderItem[] items =
            [null!, .. Enumerable.Repeat(new PlaceOrderItem(Guid.Empty, -1, Guid.Empty), OrderLimits.MaxLines)];
        string[] codes = [.. Enumerable.Repeat("", PlaceOrderValidator.MaxCodes + 1)];

        Validator.Validate(WithItems(1) with { Items = items })
            .Errors.ShouldHaveSingleItem().PropertyName.ShouldBe(nameof(PlaceOrderCommand.Items));
        Validator.Validate(WithItems(1) with { Codes = codes })
            .Errors.ShouldHaveSingleItem().PropertyName.ShouldBe(nameof(PlaceOrderCommand.Codes));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("allow", true)]
    [InlineData("ask", true)]
    [InlineData("refuse", true)]
    [InlineData("Allow", false)]
    [InlineData("", false)]
    [InlineData("never", false)]
    public void A_substitution_policy_is_one_of_the_codes_or_left_out(string? code, bool valid)
    {
        ValidationResult result = Validator.Validate(WithItems(1) with { Substitution = code });

        result.IsValid.ShouldBe(valid);
        result.Errors.ShouldAllBe(e => e.PropertyName == nameof(PlaceOrderCommand.Substitution));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("default", true)]
    [InlineData("Cash_on-delivery2", true)]
    [InlineData("", false)]
    [InlineData("a b", false)]
    [InlineData("a/b", false)]
    [InlineData("канал", false)]
    public void A_payment_channel_is_a_channels_name_or_left_out(string? channel, bool valid)
    {
        ValidationResult result = Validator.Validate(WithItems(1) with { PaymentChannel = channel });

        result.IsValid.ShouldBe(valid);
        result.Errors.ShouldAllBe(e => e.PropertyName == nameof(PlaceOrderCommand.PaymentChannel));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void A_payment_channels_name_is_no_longer_than_payments_keeps(int over, bool valid) =>
        Validator
            .Validate(
                WithItems(1) with { PaymentChannel = new string('a', PaymentLimits.MaxChannelNameLength + over) })
            .IsValid.ShouldBe(valid);

    [Fact]
    public void The_ceiling_is_well_inside_what_the_price_query_can_ask_for()
    {
        // SQL Server's parameter limit; the assertion leaves one for @Currency.
        const int sqlServerParameterLimit = 2100;

        OrderLimits.MaxLines.ShouldBeLessThan(sqlServerParameterLimit - 1);
    }

    [Fact]
    public void Two_lines_for_one_product_may_not_exceed_the_quantity_ceiling_between_them()
    {
        // Order.AddLine merges lines for one product, so a per-item bound alone does not bound the order.
        PlaceOrderCommand command = new(
            Guid.CreateVersion7(),
            [new PlaceOrderItem(Product, OrderLimits.MaxQuantity), new PlaceOrderItem(Product, 1)],
            AnAddress(),
            "EUR");

        ValidationResult result = Validator.Validate(command);

        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(e => e.PropertyName == nameof(PlaceOrderCommand.Items));
    }

    [Fact]
    public void Two_lines_for_one_product_at_the_ceiling_between_them_are_accepted()
    {
        PlaceOrderCommand command = new(
            Guid.CreateVersion7(),
            [
                new PlaceOrderItem(Product, OrderLimits.MaxQuantity - 1),
                new PlaceOrderItem(Product, 1)
            ],
            AnAddress(),
            "EUR");

        Validator.Validate(command).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void Two_products_at_the_quantity_ceiling_are_both_accepted()
    {
        // The rule is per product, which a basket-wide Sum would break by refusing this valid order.
        PlaceOrderCommand command = new(
            Guid.CreateVersion7(),
            [
                new PlaceOrderItem(Product, OrderLimits.MaxQuantity),
                new PlaceOrderItem(OtherProduct, OrderLimits.MaxQuantity)
            ],
            AnAddress(),
            "EUR");

        Validator.Validate(command).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void A_quantity_that_overflows_the_merge_is_a_400_and_not_a_500()
    {
        // Enumerable.Sum over int is checked, so the assertion is that Validate returns rather than throws.
        PlaceOrderCommand command = new(
            Guid.CreateVersion7(),
            [new PlaceOrderItem(Product, int.MaxValue), new PlaceOrderItem(Product, int.MaxValue)],
            AnAddress(),
            "EUR");

        ValidationResult result = Should.NotThrow(() => Validator.Validate(command));

        result.IsValid.ShouldBeFalse();
    }

    [Fact]
    public void A_null_item_is_a_400_and_not_a_500()
    {
        // RuleForEach skips a null element, and the handler would dereference it for a 500.
        PlaceOrderCommand command = new(
            Guid.CreateVersion7(),
            [new PlaceOrderItem(Product, 1), null!],
            AnAddress(),
            "EUR");

        ValidationResult result = Should.NotThrow(() => Validator.Validate(command));

        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(e => e.PropertyName == nameof(PlaceOrderCommand.Items));
    }

    [Fact]
    public void A_null_item_list_is_a_400_and_not_a_500()
    {
        // FluentValidation runs every validator in a rule unless Cascade(Stop), so null must not reach the next.
        PlaceOrderCommand command = new(Guid.CreateVersion7(), null!, AnAddress(), "EUR");

        ValidationResult result = Should.NotThrow(() => Validator.Validate(command));

        result.IsValid.ShouldBeFalse();
    }

    [Fact]
    public void An_omitted_CommandId_is_refused_before_any_key_is_claimed()
    {
        // An omitted CommandId binds as Guid.Empty, so one caller's id-less commands would share a key (§8.5).
        PlaceOrderCommand command = WithItems(1) with { CommandId = Guid.Empty };

        ValidationResult result = Validator.Validate(command);

        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(e => e.PropertyName == nameof(PlaceOrderCommand.CommandId));
    }

    [Fact]
    public void An_empty_order_is_refused_at_the_edge_as_well_as_in_the_domain()
    {
        // Order.Place also refuses this; here it is a 400 rather than a 500 (§5.7).
        Validator.Validate(WithItems(0)).IsValid.ShouldBeFalse();
    }

    [Theory]
    [InlineData("1 Test Street\r\nDeliver to: elsewhere", "Almaty", "050000")]
    [InlineData("1 Test Street", "Alma\u202Ety", "050000")]
    [InlineData("1 Test Street", "Almaty", "050\u0000000")]
    public void An_address_part_holding_a_control_format_or_separator_character_is_refused(
        string line1,
        string city,
        string postalCode)
    {
        PlaceOrderCommand command = WithItems(1) with { ShippingAddress = new(line1, null, city, postalCode, "KZ") };

        Validator.Validate(command).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void A_line2_holding_a_line_break_is_refused_and_a_plain_one_is_not()
    {
        Validator.Validate(WithItems(1) with { ShippingAddress = AnAddress() with { Line2 = "Flat 4\nGate" } })
            .IsValid.ShouldBeFalse();
        Validator.Validate(WithItems(1) with { ShippingAddress = AnAddress() with { Line2 = "Flat 4, Gate 2" } })
            .IsValid.ShouldBeTrue();
    }

    [Fact]
    public void An_address_with_every_delivery_detail_at_its_width_is_accepted()
    {
        AddressDto address = AnAddress() with
        {
            Apartment = new string('a', DeliveryDetails.UnitMaxLength),
            Entrance = new string('e', DeliveryDetails.UnitMaxLength),
            Floor = new string('f', DeliveryDetails.UnitMaxLength),
            EntryCode = new string('c', DeliveryDetails.EntryCodeMaxLength),
            CourierComment = new string('m', DeliveryDetails.CourierCommentMaxLength),
            LeaveAtDoor = true,
            Latitude = -90m,
            Longitude = 180m
        };

        Validator.Validate(WithItems(1) with { ShippingAddress = address }).IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData(nameof(AddressDto.Apartment))]
    [InlineData(nameof(AddressDto.Entrance))]
    [InlineData(nameof(AddressDto.Floor))]
    [InlineData(nameof(AddressDto.EntryCode))]
    [InlineData(nameof(AddressDto.CourierComment))]
    public void A_delivery_detail_past_its_width_is_refused_and_named(string detail)
    {
        // Past the widest detail's width, so one value is too long for each of them.
        string tooLong = new('x', DeliveryDetails.CourierCommentMaxLength + 1);

        PlaceOrderCommand command = WithItems(1) with { ShippingAddress = WithDetail(detail, tooLong) };

        ValidationResult result = Validator.Validate(command);

        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(e => e.PropertyName == $"{nameof(PlaceOrderCommand.ShippingAddress)}.{detail}");
    }

    [Theory]
    [InlineData(nameof(AddressDto.Apartment))]
    [InlineData(nameof(AddressDto.EntryCode))]
    [InlineData(nameof(AddressDto.CourierComment))]
    public void A_delivery_detail_holding_a_line_break_is_refused(string detail)
    {
        // A courier's label prints the comment, so a line break would forge one (ADR-213, ADR-286).
        AddressDto address = WithDetail(detail, "Ring twice\nThen leave");

        Validator.Validate(WithItems(1) with { ShippingAddress = address }).IsValid.ShouldBeFalse();
    }

    [Theory]
    [InlineData(43.25, null)]
    [InlineData(null, 76.95)]
    [InlineData(90.000001, 76.95)]
    [InlineData(43.25, -180.000001)]
    public void A_coordinate_out_of_range_or_without_its_pair_is_refused(double? latitude, double? longitude)
    {
        AddressDto address = AnAddress() with
        {
            Latitude = (decimal?)latitude,
            Longitude = (decimal?)longitude
        };

        Validator.Validate(WithItems(1) with { ShippingAddress = address }).IsValid.ShouldBeFalse();
    }

    [Theory]
    [InlineData("EUR", null, true)]
    [InlineData("EUR", "0", true)]
    [InlineData("EUR", "1.50", true)]
    [InlineData("KWD", "1.505", true)]
    [InlineData("EUR", "1.505", false)]
    [InlineData("JPY", "1.5", false)]
    [InlineData("EUR", "-1", false)]
    [InlineData("EUR", "1000000000000000", false)]
    public void A_tip_is_an_amount_of_the_orders_currency_or_left_out(string currency, string? tip, bool valid)
    {
        PlaceOrderCommand command = WithItems(1) with
        {
            Currency = currency,
            Tip = tip is null ? null : decimal.Parse(tip, CultureInfo.InvariantCulture)
        };

        ValidationResult result = Validator.Validate(command);

        result.IsValid.ShouldBe(valid);
        result.Errors.ShouldAllBe(e => e.PropertyName == nameof(PlaceOrderCommand.Tip));
    }

    [Fact]
    public void A_tip_with_no_currency_is_the_currencys_failure_and_not_a_fault()
    {
        ValidationResult result = Validator.Validate(WithItems(1) with { Currency = null!, Tip = 1m });

        result.Errors.ShouldAllBe(e => e.PropertyName == nameof(PlaceOrderCommand.Currency));
        result.IsValid.ShouldBeFalse();
    }

    [Fact]
    public void Codes_are_bounded_in_number_and_each_is_short_visible_text()
    {
        string[] full = [.. Enumerable.Repeat("SPRING", PlaceOrderValidator.MaxCodes)];

        Validator.Validate(WithItems(1) with { Codes = full }).IsValid.ShouldBeTrue();
        Validator.Validate(WithItems(1) with { Codes = [.. full, "ONE-MORE"] }).IsValid.ShouldBeFalse();
        string?[] refused = [null, "", "two\nlines", new string('x', PlaceOrderValidator.CodeMaxLength + 1)];
        foreach (string? code in refused)
            Validator.Validate(WithItems(1) with { Codes = [code!] }).IsValid.ShouldBeFalse();
    }

    private static AddressDto WithDetail(string detail, string value) =>
        detail switch
        {
            nameof(AddressDto.Apartment) => AnAddress() with { Apartment = value },
            nameof(AddressDto.Entrance) => AnAddress() with { Entrance = value },
            nameof(AddressDto.Floor) => AnAddress() with { Floor = value },
            nameof(AddressDto.EntryCode) => AnAddress() with { EntryCode = value },
            _ => AnAddress() with { CourierComment = value }
        };

    [Theory]
    [InlineData("EURO")]
    [InlineData("EU")]
    [InlineData("E1R")]
    [InlineData("EUR\n")]
    public void A_currency_that_is_not_three_letters_is_refused(string currency)
    {
        // "EUR\n" is the case \z catches and $ does not: .NET's $ matches
        // before a trailing newline, so the domain would have seen it.
        PlaceOrderCommand command = WithItems(1) with { Currency = currency };

        Validator.Validate(command).IsValid.ShouldBeFalse();
    }
}
