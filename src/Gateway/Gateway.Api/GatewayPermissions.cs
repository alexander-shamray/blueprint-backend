namespace Gateway.Api;

/// <summary>The permissions the shipped routes name (§10.2); a service registers its own (§11.4).</summary>
public static class GatewayPermissions
{
    public const string ExchangeAdmin = "exchange:admin";
    public const string InventoryAdmin = "inventory:admin";
    public const string OrdersFulfil = "orders:fulfil";
    public const string PaymentsAdmin = "payments:admin";
    public const string PrivacyErase = "privacy:erase";
}
