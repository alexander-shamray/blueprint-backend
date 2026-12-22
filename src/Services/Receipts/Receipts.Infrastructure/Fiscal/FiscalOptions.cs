using System.ComponentModel.DataAnnotations;
using Common.Infrastructure.Validation;

namespace Receipts.Infrastructure.Fiscal;

/// <summary>Who sells, and how long a receipt is asked for (ADR-357).</summary>
/// <remarks>The channels and what maps a payment to one are read apart, by <see cref="DependencyInjection"/>.
/// </remarks>
public sealed class FiscalOptions
{
    /// <summary>The configuration section, named once (§15.4).</summary>
    public const string SectionName = "Fiscal";

    public const int MaxSellerNameLength = 200;

    public const int MaxSellerTaxIdLength = 50;

    public const string MinimumGiveUpAge = "00:01:00";

    public const string MaximumGiveUpAge = "365.00:00:00";

    [Required]
    [StringLength(MaxSellerNameLength)]
    public string SellerName { get; init; } = "";

    /// <summary>What the tax authority knows the seller by, in whatever form the jurisdiction gives it.</summary>
    [Required]
    [StringLength(MaxSellerTaxIdLength)]
    public string SellerTaxId { get; init; } = "";

    /// <summary>From the first time a receipt is asked for; a jurisdiction with a time limit sets it lower.</summary>
    [TimeSpanRange(MinimumGiveUpAge, MaximumGiveUpAge)]
    public TimeSpan GiveUpAge { get; init; } = TimeSpan.FromDays(1);

    /// <summary>How long after it fell due a pending receipt is reported: half of <see cref="GiveUpAge"/>, so a person
    /// hears while the channel is still being asked.</summary>
    public TimeSpan OverdueAge => GiveUpAge / 2;
}
