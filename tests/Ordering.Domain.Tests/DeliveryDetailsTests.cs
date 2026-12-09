using Common.Domain;
using Ordering.Domain.Common;
using Shouldly;
using Xunit;

namespace Ordering.Domain.Tests;

/// <summary>An address's delivery details, on §5.3's always-valid terms (ADR-286).</summary>
public class DeliveryDetailsTests
{
    [Fact]
    public void Of_trims_each_part_and_keeps_what_was_given()
    {
        DeliveryDetails details = DeliveryDetails.Of(" 12 ", " B ", " ground ", " 1234# ", " Ring twice ", true);

        details.Apartment.ShouldBe("12");
        details.Entrance.ShouldBe("B");
        details.Floor.ShouldBe("ground");
        details.EntryCode.ShouldBe("1234#");
        details.CourierComment.ShouldBe("Ring twice");
        details.LeaveAtDoor.ShouldBeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_part_is_the_absence_of_one(string blank)
    {
        DeliveryDetails details = DeliveryDetails.Of(blank, blank, blank, blank, blank);

        details.ShouldBe(DeliveryDetails.None, "one representation of an omitted detail, as for a second line");
    }

    [Fact]
    public void A_coordinate_is_rounded_to_what_the_column_keeps()
    {
        // The event the order raises carries what the row holds; a midpoint goes to even, as the BFF's does.
        DeliveryDetails details = DeliveryDetails.Of(latitude: 43.2389494m, longitude: 76.8897005m);

        details.Latitude.ShouldBe(43.238949m);
        details.Longitude.ShouldBe(76.889700m);
    }

    [Fact]
    public void The_extreme_coordinates_are_places()
    {
        DeliveryDetails.Of(latitude: -90m, longitude: 180m).Latitude.ShouldBe(-90m);
    }

    [Theory]
    [InlineData(43.25, null)]
    [InlineData(null, 76.95)]
    [InlineData(90.000001, 76.95)]
    [InlineData(-90.000001, 76.95)]
    [InlineData(43.25, 180.000001)]
    [InlineData(43.25, -180.000001)]
    public void Of_refuses_half_a_pair_or_a_coordinate_out_of_range(double? latitude, double? longitude)
    {
        Should.Throw<DomainException>(() =>
            DeliveryDetails.Of(latitude: (decimal?)latitude, longitude: (decimal?)longitude));
    }

    [Fact]
    public void An_address_without_details_has_none_and_one_with_them_differs()
    {
        Address plain = Address.Of("1 Test Street", null, "Almaty", "050000", "KZ");
        Address withDetails = Address.Of(
            "1 Test Street",
            null,
            "Almaty",
            "050000",
            "KZ",
            DeliveryDetails.Of(apartment: "12"));

        plain.Details.ShouldBe(DeliveryDetails.None);
        withDetails.ShouldNotBe(plain, "the details are part of the value");
        Address.Erased.Details.ShouldBe(DeliveryDetails.None, "an erasure leaves no details (§11.7)");
    }
}
