using Common.Application;

namespace Exchange.Application.Flows.RequestFull;

/// <summary>Marks each flow, which the next cycle that finds no read under way answers.</summary>
/// <remarks>One statement over the rows and no aggregate, as one act marks several (§6.3). A flow with no row yet has
/// read nothing, so its first read is of everything.</remarks>
public sealed class RequestFullHandler(IUnitOfWork unit, ExchangeSwitch exchange, TimeProvider clock)
    : ICommandHandler<RequestFullCommand, Result>
{
    private const string Sql =
        """
        UPDATE exchange.ImportFlows
        SET FullRequestedAt = @Now
        WHERE @Kind IS NULL OR Kind = @Kind;
        """;

    public async Task<Result> HandleAsync(RequestFullCommand command, CancellationToken ct)
    {
        if (!exchange.On)
            return Result.Failure(ExchangeErrors.Off);

        // The column holds the member's name, and its collation takes either case.
        await unit.ExecuteRawAsync(Sql, new { Now = clock.GetUtcNow(), Kind = command.Flow }, ct);

        return Result.Success();
    }
}
