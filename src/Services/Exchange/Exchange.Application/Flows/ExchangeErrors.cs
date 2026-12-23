using Common.Application;

namespace Exchange.Application.Flows;

public static class ExchangeErrors
{
    public static readonly Error LeaseLost =
        Error.Rule("exchange.lease_lost", "Another cycle has taken the imports over.");

    public static readonly Error Off =
        Error.Rule("exchange.off", "This deployment exchanges with no ERP.");
}
