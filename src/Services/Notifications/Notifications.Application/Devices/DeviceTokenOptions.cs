namespace Notifications.Application.Devices;

/// <summary>ADR-117's and ADR-426's numbers for the device rows, refused at construction, not clamped.</summary>
/// <remarks>
/// A registered value in <c>ContactOptions</c>' refusing shape, not a bound section: the records decide each bound,
/// this type holds its number, and a value no environment varies earns no options type (§15.4).
/// </remarks>
public sealed record DeviceTokenOptions
{
    /// <summary>
    /// The 270 days after which FCM expires an inactive token itself; a longer window keeps dead rows.
    /// </summary>
    private static readonly TimeSpan MaximumStaleAfter = TimeSpan.FromDays(270);

    /// <summary>The platform's numbers: thirty days unseen, ten rows, a step of a thousand, twenty new a day.</summary>
    public DeviceTokenOptions()
        : this(TimeSpan.FromDays(30), 10, 1000, TimeSpan.FromDays(1), 20)
    {
    }

    public DeviceTokenOptions(
        TimeSpan staleAfter,
        int maxPerSubject,
        long maxSequenceStep,
        TimeSpan newInstallationWindow,
        int maxNewInstallations)
    {
        StaleAfter = staleAfter > TimeSpan.Zero && staleAfter <= MaximumStaleAfter
            ? staleAfter
            : throw Refused(
                nameof(StaleAfter),
                staleAfter,
                $"{nameof(StaleAfter)} must be positive and at most {MaximumStaleAfter} (ADR-117).");

        MaxPerSubject = maxPerSubject > 0
            ? maxPerSubject
            : throw Refused(nameof(MaxPerSubject), maxPerSubject, "A subject keeps one row at least.");

        MaxSequenceStep = maxSequenceStep > 0
            ? maxSequenceStep
            : throw Refused(
                nameof(MaxSequenceStep),
                maxSequenceStep,
                "A step of zero would refuse every request above a row's own sequence.");

        NewInstallationWindow = newInstallationWindow > TimeSpan.Zero
            ? newInstallationWindow
            : throw Refused(
                nameof(NewInstallationWindow),
                newInstallationWindow,
                "A window of zero would count no installation.");

        MaxNewInstallations = maxNewInstallations > 0
            ? maxNewInstallations
            : throw Refused(
                nameof(MaxNewInstallations),
                maxNewInstallations,
                "An allowance of zero would refuse every new device.");
    }

    /// <summary>How long a row may go unseen before the retention pass deletes it; FCM's measure of stale.</summary>
    public TimeSpan StaleAfter { get; }

    /// <summary>The rows a subject may hold; a registration past it clears the one seen least recently.</summary>
    public int MaxPerSubject { get; }

    /// <summary>How far above a row's sequence a request may be, so none puts a row out of an app's reach.</summary>
    public long MaxSequenceStep { get; }

    /// <summary>How long a subject's count of new installations runs before it starts again (ADR-426).</summary>
    public TimeSpan NewInstallationWindow { get; }

    /// <summary>The rows a subject may add in one window, live or since cleared, which no other cap counts.</summary>
    public int MaxNewInstallations { get; }

    // Names the property, as ContactOptions does, which a constructor argument name would not (CA2208).
    private static ArgumentOutOfRangeException Refused(string member, object value, string message) =>
        new(member, value, message);
}
