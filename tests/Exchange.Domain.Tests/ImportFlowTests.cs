using Common.Domain;
using Exchange.Domain.Flows;
using Shouldly;
using Xunit;

namespace Exchange.Domain.Tests;

/// <summary>What a flow reads next, and when everything is read again (ADR-368).</summary>
public sealed class ImportFlowTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private static readonly FlowPace Pace =
        new(TimeSpan.FromMinutes(5), new TimeOnly(1, 0), TimeSpan.FromMinutes(15));

    private readonly ImportFlow _flow = new(FlowKey.Products, FlowKind.Products);

    [Fact]
    public void A_location_is_a_stock_flows_alone()
    {
        Guid location = Guid.CreateVersion7();

        Should.Throw<DomainException>(() => new ImportFlow(FlowKey.Prices, FlowKind.Prices, location));
        Should.Throw<DomainException>(() => new ImportFlow(FlowKey.Stock(location), FlowKind.Stock));
        new ImportFlow(FlowKey.Stock(location), FlowKind.Stock, location).LocationId.ShouldBe(location);
    }

    [Fact]
    public void A_key_fits_its_column() =>
        FlowKey.Stock(Guid.CreateVersion7()).Value.Length.ShouldBeLessThanOrEqualTo(FlowKey.MaxLength);

    [Fact]
    public void The_first_read_is_of_everything_and_the_next_goes_on_from_its_end_once_due()
    {
        _flow.NextRead(Noon, Pace).ShouldBe(new FlowRead(null, Full: true, ReadId: null, Noon, Noon));

        ReadWhole(Noon, "c1");

        _flow.NextRead(Noon.AddMinutes(5).AddTicks(-1), Pace).ShouldBeNull();
        _flow.NextRead(Noon.AddMinutes(5), Pace)
            .ShouldBe(new FlowRead("c1", Full: false, ReadId: null, Noon.AddMinutes(5), Noon.AddMinutes(5)));
    }

    [Fact]
    public void A_read_with_pages_left_goes_on_at_once_as_the_read_it_is()
    {
        Guid read = Guid.CreateVersion7();
        Take(Noon, "p2", more: true, read);

        _flow.NextRead(Noon, Pace).ShouldBe(new FlowRead("p2", Full: true, read, Noon, Noon));
        _flow.LastFullAt.ShouldBeNull("a read that has not ended has read nothing whole");

        Take(Noon.AddMinutes(2), "c1", more: false, read);

        _flow.LastFullAt.ShouldBe(Noon, "what changed after a read began is not in it for certain");
        _flow.LastReadAt.ShouldBe(Noon.AddMinutes(2));
        _flow.ReadId.ShouldBeNull();
        _flow.Full.ShouldBeFalse();
    }

    [Fact]
    public void Everything_is_read_again_once_the_days_hour_has_passed()
    {
        ReadWhole(Noon, "c1");
        DateTimeOffset due = new(2026, 12, 24, 1, 0, 0, TimeSpan.Zero);

        _flow.NextRead(due.AddTicks(-1), Pace)!.Full.ShouldBeFalse();
        _flow.NextRead(due, Pace).ShouldBe(new FlowRead(null, Full: true, ReadId: null, due, due));

        ReadWhole(due, "c2");

        _flow.NextRead(due.AddMinutes(5), Pace)!.Full.ShouldBeFalse("one full read answers a day");
    }

    [Theory]
    [InlineData(0, 59, 22)]
    [InlineData(1, 0, 23)]
    [InlineData(23, 59, 23)]
    public void The_hour_last_fell_due_today_or_yesterday(int hour, int minute, int day) =>
        Pace.LastFullDue(new DateTimeOffset(2026, 12, 23, hour, minute, 0, TimeSpan.Zero))
            .ShouldBe(new DateTimeOffset(2026, 12, day, 1, 0, 0, TimeSpan.Zero));

    [Fact]
    public void A_failed_try_waits_and_asks_for_the_same_page()
    {
        Take(Noon, "p2", more: true);
        _flow.Failed(Noon, Pace);

        _flow.NextRead(Noon + FlowPace.RetryDelay - TimeSpan.FromTicks(1), Pace).ShouldBeNull();
        _flow.NextRead(Noon + FlowPace.RetryDelay, Pace)!.After.ShouldBe("p2");
    }

    [Fact]
    public void A_lost_cursor_starts_the_flow_from_nothing()
    {
        ReadWhole(Noon, "c1");
        _flow.Failed(Noon.AddMinutes(5), Pace, cursorLost: true);

        DateTimeOffset retry = Noon.AddMinutes(5) + FlowPace.RetryDelay;
        _flow.NextRead(retry, Pace).ShouldBe(new FlowRead(null, Full: true, ReadId: null, retry, retry));
    }

    [Theory]
    [InlineData(15, true)]
    [InlineData(14, false)]
    public void An_outage_as_long_as_the_pace_says_is_followed_by_a_read_of_everything(int minutes, bool full)
    {
        ReadWhole(Noon, "c1");
        DateTimeOffset failed = Noon.AddMinutes(5);
        _flow.Failed(failed, Pace);
        _flow.Failed(failed.AddMinutes(1), Pace);

        DateTimeOffset back = failed.AddMinutes(minutes);
        Take(back, "c2", more: false);

        _flow.FailingSince.ShouldBeNull();
        _flow.NextRead(back.AddMinutes(5), Pace)!.Full.ShouldBe(full);
    }

    [Fact]
    public void The_first_try_is_remembered_however_often_the_first_read_starts_over()
    {
        Take(Noon, "p2", more: true);
        _flow.Failed(Noon.AddMinutes(1), Pace, cursorLost: true);

        Take(Noon.AddMinutes(8), "p2", more: true);

        _flow.FirstTriedAt.ShouldBe(Noon);
        _flow.FullStartedAt.ShouldBe(Noon.AddMinutes(8));
    }

    [Fact]
    public void A_try_that_failed_is_the_first_try_too()
    {
        _flow.Failed(Noon, Pace);
        Take(Noon.AddMinutes(1), "c1", more: false);

        _flow.FirstTriedAt.ShouldBe(Noon);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Products_tried_again_after_a_long_silence_and_no_page_are_first_tried_then(bool fails)
    {
        _flow.Failed(Noon, Pace);
        _flow.Failed(Noon + Pace.StaleAfter, Pace);
        _flow.FirstTriedAt.ShouldBe(Noon, "a flow that goes on failing grows older");

        DateTimeOffset offeredAgain = Noon + (Pace.StaleAfter * 2) + TimeSpan.FromTicks(1);
        if (fails)
            _flow.Failed(offeredAgain, Pace);
        else
            Take(offeredAgain, "p2", more: true);

        _flow.FirstTriedAt.ShouldBe(offeredAgain);
    }

    [Fact]
    public void A_silence_after_a_page_or_of_a_locations_stock_is_no_new_start()
    {
        Take(Noon, "p2", more: true);
        _flow.Failed(Noon, Pace);
        _flow.Failed(Noon.AddHours(1), Pace);
        _flow.FirstTriedAt.ShouldBe(Noon);

        Guid location = Guid.CreateVersion7();
        ImportFlow stock = new(FlowKey.Stock(location), FlowKind.Stock, location);
        stock.Failed(Noon, Pace);
        stock.Failed(Noon.AddHours(1), Pace);
        stock.FirstTriedAt.ShouldBe(Noon);
    }

    [Fact]
    public void An_unconfirmed_location_ends_a_read_of_changes_and_not_one_of_everything()
    {
        Take(Noon, "p2", more: true);
        _flow.NextRead(Noon.AddSeconds(1), Pace, unconfirmed: true)!.After.ShouldBe("p2");
        Take(Noon.AddSeconds(1), "c1", more: false);

        Take(Noon.AddMinutes(6), "c2", more: true);
        DateTimeOffset now = Noon.AddMinutes(6).AddSeconds(1);

        _flow.NextRead(now, Pace)!.After.ShouldBe("c2");
        _flow.NextRead(now, Pace, unconfirmed: true).ShouldBe(new FlowRead(null, Full: true, ReadId: null, now, now));
    }

    [Fact]
    public void An_unconfirmed_location_is_read_whole_whatever_its_flow_has_read()
    {
        ReadWhole(Noon, "c1");

        _flow.NextRead(Noon.AddSeconds(1), Pace, unconfirmed: true)!.Full.ShouldBeTrue();
    }

    [Fact]
    public void A_read_s_later_pages_say_no_later_than_when_it_began()
    {
        Take(Noon, "p2", more: true);
        _flow.NextRead(Noon.AddMinutes(1), Pace)!.Began.ShouldBe(Noon);
        Take(Noon.AddMinutes(1), "c1", more: false);

        Take(Noon.AddMinutes(6), "c2", more: true);
        _flow.NextRead(Noon.AddMinutes(7), Pace)!.Began.ShouldBe(
            Noon.AddMinutes(1),
            "a read of changes keeps no start, and the one before it ended earlier");
    }

    private void ReadWhole(DateTimeOffset at, string next) => Take(at, next, more: false);

    private void Take(DateTimeOffset at, string next, bool more, Guid? readId = null) =>
        _flow.Took(_flow.NextRead(at, Pace)!, next, more, readId, at, Pace);
}
