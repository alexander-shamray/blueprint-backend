using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Common.Infrastructure.Persistence;

/// <summary>The retry a SQL Server registration takes, which makes §6.3's execution strategy a real one.</summary>
public static class SqlServerRetry
{
    // SqlClient's number for a connect that timed out on Linux. EF Core lists only Windows' 10060.
    private const int LinuxConnectTimeout = 258;

    public static SqlServerDbContextOptionsBuilder EnableTransientRetry(this SqlServerDbContextOptionsBuilder sql) =>
        sql.EnableRetryOnFailure([LinuxConnectTimeout]);
}
