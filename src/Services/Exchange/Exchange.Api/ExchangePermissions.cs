namespace Exchange.Api;

/// <summary>Exchange's permission vocabulary (§11.4).</summary>
public static class ExchangePermissions
{
    /// <summary>An operator's, which the gateway's route asks for too (§10.2, ADR-368).</summary>
    public const string Admin = "exchange:admin";
}
