using Common.Infrastructure.Switching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ordering.Application.Carts.Sharing;
using Ordering.Infrastructure.Persistence;

namespace Ordering.Infrastructure.Carts;

/// <summary>Deletes each cart nobody has changed for its window in <see cref="CartOptions"/> (ADR-349, ADR-350),
/// and each shared or returned one past <see cref="SharedCartOptions.Window"/> (ADR-355).</summary>
public sealed class AbandonedCartService(
    IServiceScopeFactory scopes,
    IOptions<CartOptions> options,
    SharedCartOptions sharing,
    ILogger<AbandonedCartService> log,
    OperatorSwitches? switches = null)
    : ExpiredRowsService(scopes, switches)
{
    /// <summary>The name ADR-113's switches would read; ADR-104 gives Ordering none, so here nothing does.</summary>
    public const string Name = "abandoned-carts";

    private static readonly Action<ILogger, int, Exception?> Deleted =
        LoggerMessage.Define<int>(
            LogLevel.Information,
            new EventId(1, nameof(Deleted)),
            "Deleted {Rows} abandoned cart(s).");

    private static readonly Action<ILogger, Exception?> PassFailed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(2, nameof(PassFailed)),
            "Deleting abandoned carts failed; retrying next pass.");

    private const string CustomersSql =
        """
        DELETE TOP (@BatchSize) FROM ordering.Carts
        WHERE ChangedAt < @Before;
        """;

    private const string VisitorsSql =
        """
        DELETE TOP (@BatchSize) FROM ordering.VisitorCarts
        WHERE ChangedAt < @Before;
        """;

    private const string SharedSql =
        """
        DELETE TOP (@BatchSize) FROM ordering.SharedCarts
        WHERE ExpiresAt < @Before;
        """;

    private const string ReturnedSql =
        """
        DELETE TOP (@BatchSize) FROM ordering.ReturnedCarts
        WHERE ReturnedAt < @Before;
        """;

    public override string SwitchName => Name;

    protected override IReadOnlyList<(string Sql, TimeSpan Window)> Deletes =>
    [
        (CustomersSql, options.Value.AbandonedAfter),
        (VisitorsSql, options.Value.VisitorAbandonedAfter),
        (SharedSql, sharing.Window),
        (ReturnedSql, sharing.Window)
    ];

    protected override void OnDeleted(int rows) => Deleted(log, rows, null);

    protected override void OnPassFailed(Exception exception) => PassFailed(log, exception);
}
