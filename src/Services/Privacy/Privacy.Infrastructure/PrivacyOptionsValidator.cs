using Microsoft.Extensions.Options;
using Privacy.Application.ErasureRequests;
using Privacy.Domain.ErasureRequests;

namespace Privacy.Infrastructure;

/// <summary>Refuses to start on a responder set or a service level no request could be raised with.</summary>
/// <remarks>Checked here as well as in the aggregate, so a mistake is the host's, not a request's (§15.4).</remarks>
internal sealed class PrivacyOptionsValidator : IValidateOptions<PrivacyOptions>
{
    public ValidateOptionsResult Validate(string? name, PrivacyOptions options)
    {
        List<string> failures = [];

        string? unfit = ErasureRequest.WhyNotAResponderSet(options.Responders);
        if (unfit is not null)
            failures.Add($"Privacy:Responders: {unfit} (ADR-092)");

        if (options.CompletionSlo <= TimeSpan.Zero)
            failures.Add("Privacy:CompletionSlo is missing or not positive; it is the adopter's reading of the law.");

        // Empty is a deployment with no worker's data, which raises no request about one (ADR-276).
        string? unfitForWorkers = options.WorkerResponders.Count == 0
            ? null
            : ErasureRequest.WhyNotAResponderSet(options.WorkerResponders);
        if (unfitForWorkers is not null)
            failures.Add($"Privacy:WorkerResponders: {unfitForWorkers} (ADR-276)");

        if (options.WorkerRetentionLimit is null && options.WorkerResponders.Count > 0)
        {
            failures.Add(
                "Privacy:WorkerRetentionLimit is missing and Privacy:WorkerResponders names a holder; it is the " +
                "adopter's reading of the law, and 00:00:00 is none (ADR-289).");
        }

        if (options.WorkerRetentionLimit is { } limit && !ErasureRequest.IsRetentionLimit(limit))
        {
            failures.Add(
                "Privacy:WorkerRetentionLimit is negative or over " +
                $"{ErasureRequest.MaxRetentionLimit.Days} days (ADR-276).");
        }

        if (options.WorkerRetentionLimit > TimeSpan.Zero && options.WorkerResponders.Count == 0)
            failures.Add("Privacy:WorkerRetentionLimit is set and Privacy:WorkerResponders names nobody it is for.");

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
