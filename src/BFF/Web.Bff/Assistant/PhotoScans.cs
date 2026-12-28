using Microsoft.Extensions.Options;

namespace Web.Bff.Assistant;

/// <summary>What <see cref="PhotoScans.TryBegin"/> answered a frame.</summary>
public enum FrameStart
{
    Started,
    Running,
    Spent,
    Busy,
    Unknown
}

/// <summary>The scans open now, one a customer, in memory as ADR-153's single replica allows (ADR-369).</summary>
public sealed class PhotoScans : IDisposable
{
    /// <summary>
    /// The frames the host reads at once: each holds its photo, its base64 text and the request's body, so this,
    /// <see cref="MaxUploading"/> and <see cref="PhotoScanEndpoints.MaxFrameBytes"/> bound the memory photos take.
    /// </summary>
    public const int MaxReading = 16;

    /// <summary>The frames that may be arriving at once, apart from those read, so slow uploads keep no frame that has
    /// arrived from its reading (ADR-424).</summary>
    public const int MaxUploading = 3 * MaxReading;

    /// <summary>How often a timer forgets the scans that ended, so none waits for its customer to come back.</summary>
    public static readonly TimeSpan SweepPeriod = TimeSpan.FromMinutes(1);

    private readonly Lock _gate = new();

    private readonly Dictionary<Guid, PhotoScan> _byCustomer = [];

    private readonly int _maxCustomers;

    private readonly TimeSpan _lifetime;

    private readonly TimeProvider _time;

    private readonly ITimer _sweep;

    // Both by customer and not by scan, so opening another scan takes no second place among those the host has.
    private readonly HashSet<Guid> _uploading = [];

    private readonly HashSet<Guid> _reading = [];

    public PhotoScans(IOptions<AssistantOptions> options, TimeProvider time)
    {
        _maxCustomers = options.Value.MaxCallers;
        _lifetime = options.Value.ScanLifetime;
        _time = time;
        _sweep = time.CreateTimer(_ => Sweep(), null, SweepPeriod, SweepPeriod);
    }

    /// <summary>The scans held, for the retention test.</summary>
    internal int Held
    {
        get
        {
            lock (_gate)
            {
                return _byCustomer.Count;
            }
        }
    }

    /// <summary>Opens a customer's scan in place of any they had, or null while the host holds as many as it may.
    /// </summary>
    public PhotoScan? Open(
        Guid customer,
        string locale,
        RegularPurchasesRead read,
        IReadOnlyList<RegularProduct> regular)
    {
        lock (_gate)
        {
            Forget();

            if (_byCustomer.Count >= _maxCustomers && !_byCustomer.ContainsKey(customer))
                return null;

            return _byCustomer[customer] =
                new PhotoScan(customer, locale, read, regular, _time.GetUtcNow() + _lifetime);
        }
    }

    /// <summary>Lets one frame of a scan arrive, or says why not; <see cref="End"/> follows a start.</summary>
    /// <remarks>Refused too while every reading place is taken, which spares a client the upload (ADR-424).</remarks>
    public FrameStart TryBegin(Guid customer, string id, out PhotoScan? scan)
    {
        lock (_gate)
        {
            scan = Find(customer, id);

            FrameStart start = scan switch
            {
                null => FrameStart.Unknown,
                _ when _uploading.Contains(customer) || _reading.Contains(customer) => FrameStart.Running,
                { Frames: >= PhotoScan.MaxFrames } => FrameStart.Spent,
                _ when _uploading.Count >= MaxUploading || _reading.Count >= MaxReading => FrameStart.Busy,
                _ => FrameStart.Started
            };

            if (start == FrameStart.Started)
            {
                scan!.Frames++;
                _uploading.Add(customer);
            }

            return start;
        }
    }

    /// <summary>Moves a frame that has arrived to a reading place, or says there is none; that frame is not counted.
    /// </summary>
    public bool TryRead(PhotoScan scan)
    {
        lock (_gate)
        {
            if (_reading.Count >= MaxReading)
            {
                scan.Frames--;

                return false;
            }

            _uploading.Remove(scan.Customer);
            _reading.Add(scan.Customer);

            return true;
        }
    }

    public void End(PhotoScan scan)
    {
        lock (_gate)
        {
            _uploading.Remove(scan.Customer);
            _reading.Remove(scan.Customer);
        }
    }

    /// <summary>Forgets a customer's scan, and says whether it was there.</summary>
    public bool Close(Guid customer, string id)
    {
        lock (_gate)
        {
            return Find(customer, id) is not null && _byCustomer.Remove(customer);
        }
    }

    /// <summary>Stops the sweep when the host's container is disposed.</summary>
    public void Dispose() => _sweep.Dispose();

    private PhotoScan? Find(Guid customer, string id) =>
        _byCustomer.TryGetValue(customer, out PhotoScan? scan) && scan.Id == id && scan.ExpiresAt > _time.GetUtcNow()
            ? scan
            : null;

    private void Sweep()
    {
        lock (_gate)
        {
            Forget();
        }
    }

    private void Forget()
    {
        DateTimeOffset now = _time.GetUtcNow();

        foreach ((Guid customer, PhotoScan scan) in _byCustomer)
        {
            if (scan.ExpiresAt <= now)
                _byCustomer.Remove(customer);
        }
    }
}
