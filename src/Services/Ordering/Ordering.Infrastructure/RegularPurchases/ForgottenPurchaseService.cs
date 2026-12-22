using Common.Infrastructure.Switching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Ordering.Application.RegularPurchases;
using Ordering.Infrastructure.Persistence;

namespace Ordering.Infrastructure.RegularPurchases;

/// <summary>Deletes each product of a profile not bought for <see cref="RegularPurchaseOptions.Window"/>, and the
/// reminder of a customer who bought none of theirs for it, which nothing else does for one who does no more here
/// (ADR-353, ADR-364).</summary>
public sealed class ForgottenPurchaseService(
    IServiceScopeFactory scopes,
    RegularPurchaseOptions options,
    ILogger<ForgottenPurchaseService> log,
    OperatorSwitches? switches = null)
    : ExpiredRowsService(scopes, switches)
{
    /// <summary>The name ADR-113's switches would read; ADR-104 gives Ordering none, so here nothing does.</summary>
    public const string Name = "forgotten-purchases";

    private static readonly Action<ILogger, int, Exception?> Deleted =
        LoggerMessage.Define<int>(
            LogLevel.Information,
            new EventId(1, nameof(Deleted)),
            "Deleted {Rows} regular purchase(s) and reminder(s) past their window.");

    private static readonly Action<ILogger, Exception?> PassFailed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(2, nameof(PassFailed)),
            "Deleting regular purchases past their window failed; retrying next pass.");

    private const string Sql =
        """
        DELETE TOP (@BatchSize) FROM ordering.RegularPurchases
        WHERE LastBoughtAt < @Before;
        """;

    private const string RemindersSql =
        """
        DELETE TOP (@BatchSize) FROM ordering.RunningOutReminders
        WHERE LastBoughtAt < @Before;
        """;

    public override string SwitchName => Name;

    protected override IReadOnlyList<(string Sql, TimeSpan Window)> Deletes =>
        [(Sql, options.Window), (RemindersSql, options.Window)];

    protected override void OnDeleted(int rows) => Deleted(log, rows, null);

    protected override void OnPassFailed(Exception exception) => PassFailed(log, exception);
}
