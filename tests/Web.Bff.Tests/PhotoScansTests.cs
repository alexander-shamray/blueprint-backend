using Microsoft.Extensions.Options;
using Shouldly;
using Web.Bff.Assistant;
using Xunit;

namespace Web.Bff.Tests;

/// <summary>What ADR-369's store lets in, and that it forgets a scan by itself.</summary>
public sealed class PhotoScansTests : IDisposable
{
    private readonly Clock _clock = new();

    private readonly AssistantOptions _options = new() { MaxCallers = PhotoScans.MaxUploading + 1 };

    private readonly PhotoScans _scans;

    public PhotoScansTests() => _scans = new PhotoScans(Options.Create(_options), _clock);

    public void Dispose() => _scans.Dispose();

    [Fact]
    public void A_scan_ends_with_its_lifetime_and_the_sweep_forgets_it_with_nobody_asking()
    {
        (Guid customer, PhotoScan scan) = Open();

        _clock.Now += _options.ScanLifetime - TimeSpan.FromSeconds(1);
        _clock.Sweep!();
        _scans.Held.ShouldBe(1);
        _clock.Now += TimeSpan.FromSeconds(1);

        _scans.TryBegin(customer, scan.Id, out _).ShouldBe(FrameStart.Unknown);
        _scans.Held.ShouldBe(1, "nothing has swept it yet");
        _clock.Sweep!();
        _scans.Held.ShouldBe(0);
        _clock.Period.ShouldBe(PhotoScans.SweepPeriod);
    }

    [Fact]
    public void A_customer_has_one_scan_and_another_customer_cannot_reach_it()
    {
        (Guid customer, PhotoScan first) = Open();
        PhotoScan second = _scans.Open(customer, "en", RegularPurchasesRead.Read, []).ShouldNotBeNull();

        _scans.TryBegin(customer, first.Id, out _).ShouldBe(FrameStart.Unknown);
        _scans.TryBegin(Guid.CreateVersion7(), second.Id, out _).ShouldBe(FrameStart.Unknown);
        _scans.Close(Guid.CreateVersion7(), second.Id).ShouldBeFalse();
        _scans.Close(customer, second.Id).ShouldBeTrue();
        _scans.Held.ShouldBe(0);
    }

    [Fact]
    public void One_frame_of_a_scan_is_read_at_a_time_and_a_scan_takes_so_many()
    {
        (Guid customer, PhotoScan scan) = Open();

        for (int i = 0; i < PhotoScan.MaxFrames; i++)
        {
            _scans.TryBegin(customer, scan.Id, out _).ShouldBe(FrameStart.Started);
            _scans.TryBegin(customer, scan.Id, out _).ShouldBe(FrameStart.Running);
            _scans.End(scan);
        }

        _scans.TryBegin(customer, scan.Id, out _).ShouldBe(FrameStart.Spent);
    }

    [Fact]
    public void Opening_another_scan_while_a_frame_is_read_takes_no_second_place()
    {
        (Guid customer, PhotoScan first) = Open();
        _scans.TryBegin(customer, first.Id, out _).ShouldBe(FrameStart.Started);
        PhotoScan second = _scans.Open(customer, "en", RegularPurchasesRead.Read, []).ShouldNotBeNull();

        _scans.TryBegin(customer, second.Id, out _).ShouldBe(FrameStart.Running);
        _scans.End(first);
        _scans.TryBegin(customer, second.Id, out _).ShouldBe(FrameStart.Started);
    }

    [Fact]
    public void The_host_reads_so_many_frames_at_once_and_one_that_ends_makes_room()
    {
        (Guid Customer, PhotoScan Scan)[] all = [.. Enumerable.Range(0, PhotoScans.MaxReading + 1).Select(_ => Open())];

        foreach ((Guid customer, PhotoScan scan) in all[..^1])
        {
            _scans.TryBegin(customer, scan.Id, out _).ShouldBe(FrameStart.Started);
            _scans.TryRead(scan).ShouldBeTrue();
        }

        _scans.TryBegin(all[0].Customer, all[0].Scan.Id, out _).ShouldBe(FrameStart.Running);
        _scans.TryBegin(all[^1].Customer, all[^1].Scan.Id, out _).ShouldBe(FrameStart.Busy);
        _scans.End(all[0].Scan);
        _scans.TryBegin(all[^1].Customer, all[^1].Scan.Id, out _).ShouldBe(FrameStart.Started);
    }

    [Fact]
    public void Frames_still_arriving_take_no_reading_place_and_have_a_bound_of_their_own()
    {
        (Guid Customer, PhotoScan Scan)[] all =
            [.. Enumerable.Range(0, PhotoScans.MaxUploading + 1).Select(_ => Open())];

        foreach ((Guid customer, PhotoScan scan) in all[..^1])
            _scans.TryBegin(customer, scan.Id, out _).ShouldBe(FrameStart.Started);

        _scans.TryBegin(all[^1].Customer, all[^1].Scan.Id, out _).ShouldBe(FrameStart.Busy);
        _scans.TryRead(all[0].Scan).ShouldBeTrue("no upload holds a reading place");
        _scans.TryBegin(all[^1].Customer, all[^1].Scan.Id, out _).ShouldBe(FrameStart.Started);
    }

    [Fact]
    public void A_frame_that_arrives_to_a_host_with_no_reading_place_is_not_counted()
    {
        (Guid Customer, PhotoScan Scan)[] all = [.. Enumerable.Range(0, PhotoScans.MaxReading + 1).Select(_ => Open())];

        foreach ((Guid customer, PhotoScan scan) in all)
            _scans.TryBegin(customer, scan.Id, out _).ShouldBe(FrameStart.Started);

        foreach ((_, PhotoScan scan) in all[..^1])
            _scans.TryRead(scan).ShouldBeTrue();

        PhotoScan late = all[^1].Scan;
        _scans.TryRead(late).ShouldBeFalse();
        late.Frames.ShouldBe(0);
        _scans.End(late);
        _scans.End(all[0].Scan);
        _scans.TryBegin(late.Customer, late.Id, out _).ShouldBe(FrameStart.Started);
    }

    [Fact]
    public void A_full_host_opens_no_scan_until_one_ends_and_still_replaces_a_customer_s_own()
    {
        (Guid customer, _) = Open();

        for (int i = 1; i < _options.MaxCallers; i++)
            Open();

        _scans.Open(Guid.CreateVersion7(), "en", RegularPurchasesRead.Read, []).ShouldBeNull();
        _scans.Open(customer, "en", RegularPurchasesRead.Read, []).ShouldNotBeNull();
        _clock.Now += _options.ScanLifetime;
        _scans.Open(Guid.CreateVersion7(), "en", RegularPurchasesRead.Read, []).ShouldNotBeNull();
    }

    [Fact]
    public void A_full_list_still_takes_a_regular_product_so_none_shown_is_said_to_be_unseen()
    {
        RegularProduct milk = new(Guid.CreateVersion7(), "Milk");
        PhotoScan scan =
            _scans.Open(Guid.CreateVersion7(), "en", RegularPurchasesRead.Read, [milk]).ShouldNotBeNull();
        (string, int)[] many = [.. Enumerable.Range(0, PhotoScan.MaxFound + 1).Select(i => ($"Jar {i}", 0))];

        scan.Add(new FrameReport(many, [], "move_back")).Found.Count.ShouldBe(PhotoScan.MaxFound);
        ScanView view = scan.Add(new FrameReport([("Another jar", 0), ("Milk", 1)], [], FrameReader.Done));

        view.Found.Count.ShouldBe(PhotoScan.MaxFound + 1);
        view.Found[^1].ProductId.ShouldBe(milk.ProductId);
        view.RegularNotSeen.ShouldBeEmpty();
    }

    private (Guid Customer, PhotoScan Scan) Open()
    {
        Guid customer = Guid.CreateVersion7();

        return (customer, _scans.Open(customer, "en", RegularPurchasesRead.Read, []).ShouldNotBeNull());
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);

        public Action? Sweep { get; private set; }

        public TimeSpan Period { get; private set; }

        public override DateTimeOffset GetUtcNow() => Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Sweep = () => callback(state);
            Period = period;

            return base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }
}
