using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Ordering.Application.Orders;
using Ordering.Domain.Orders;
using Ordering.Infrastructure.Messaging;

namespace Ordering.Infrastructure.PriceHold;

/// <summary>The rules configuration last stated that could be meant; one that could not changes nothing.</summary>
/// <remarks>
/// No <see cref="IOptionsMonitor{TOptions}"/>, whose reload throws on a value out of bounds. A hosted service only to
/// be built as the host starts, which then refuses rules it has nothing to keep in place of.
/// </remarks>
internal sealed class ReloadingPriceHoldRules : IPriceHoldRules, IHostedService, IDisposable
{
    private static readonly Action<ILogger, string, Exception?> Kept =
        LoggerMessage.Define<string>(
            LogLevel.Error,
            new EventId(1, nameof(Kept)),
            "The price rules could not be taken, so those last read still hold. {Reason}");

    private readonly Lock _reloading = new();
    private readonly IConfiguration _configuration;
    private readonly TimeSpan _stockTimeout;
    private readonly ILogger _log;
    private readonly IDisposable _watch;

    private volatile PriceHoldRules _current;
    private bool _fileRead;
    private string? _failure;

    public ReloadingPriceHoldRules(
        IConfiguration configuration,
        IOptions<OrderFulfilmentTimeouts> timeouts,
        ILogger<ReloadingPriceHoldRules> log)
    {
        _configuration = configuration;
        _stockTimeout = timeouts.Value.StockTimeoutDelay;
        _log = log;
        _fileRead = FileIsThere;
        _current = Read();
        _watch = ChangeToken.OnChange(configuration.GetReloadToken, Reload);

        // For a change between that read and the watch.
        Reload();
    }

    public PriceHoldRules Current => _current;

    private bool FileIsThere => _configuration[PriceHoldOptions.FileReadKey] is not null;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public void Dispose() => _watch.Dispose();

    private void Reload()
    {
        lock (_reloading)
        {
            string? failure = null;
            try
            {
                // Read before the file is asked for, or one that goes between the two leaves the defaults in force.
                PriceHoldRules read = Read();
                bool there = FileIsThere;
                if (_fileRead && !there)
                    failure = "Their file is gone.";
                else
                {
                    _current = read;
                    _fileRead = there;
                }
            }
            catch (OptionsValidationException ex)
            {
                failure = ex.Message;
            }

            // One write can raise several file events, each of which reloads.
            if (failure is not null && failure != _failure)
                Kept(_log, failure, null);
            _failure = failure;
        }
    }

    private PriceHoldRules Read()
    {
        PriceHoldOptions options;
        try
        {
            options = PriceHoldOptions.Bind(_configuration);
        }
        catch (InvalidOperationException ex)
        {
            throw Refused([ex.Message]);
        }

        List<string> failures = PriceHoldOptionsValidator.Failures(options, _stockTimeout);
        return failures.Count == 0 ? options.ToRules() : throw Refused(failures);
    }

    private static OptionsValidationException Refused(IEnumerable<string> failures) =>
        new(PriceHoldOptions.SectionName, typeof(PriceHoldOptions), failures);
}
