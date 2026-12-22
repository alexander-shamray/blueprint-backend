using System.ComponentModel.DataAnnotations;
using Common.Infrastructure.Validation;

namespace Receipts.Infrastructure.Retention;

/// <summary>ADR-053's one options class for this service: how long a deployment has to keep its receipts.</summary>
public sealed class ReceiptsJurisdictionOptions
{
    /// <summary>The configuration section, named once (§15.4).</summary>
    public const string SectionName = "Jurisdiction";

    /// <summary>One second rather than zero, which reads on a values file as "not configured".</summary>
    public const string MinimumWindow = "00:00:01";

    /// <summary>A hundred years, since a statute may ask for more than ten; past it a value is a typo.</summary>
    public const string MaximumWindow = "36500.00:00:00";

    /// <summary>Kept after the last thing that happened to the order here; nullable so <c>[Required]</c> sees a
    /// missing key.</summary>
    [Required]
    [TimeSpanRange(MinimumWindow, MaximumWindow)]
    public TimeSpan? ReceiptRetention { get; init; }
}
