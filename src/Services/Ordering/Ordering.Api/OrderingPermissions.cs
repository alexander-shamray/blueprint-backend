namespace Ordering.Api;

/// <summary>Ordering's permission vocabulary (§11.4), one policy per name in <c>Program.cs</c>.</summary>
/// <remarks>
/// <c>orders:delivery-address</c> belongs to a host, not a person (ADR-052); the last two are staff's (ADR-028,
/// ADR-274). <c>orders:admin</c> and <c>orders:personal-data</c> are claims a handler reads, not policies (§11.4).
/// </remarks>
public static class OrderingPermissions
{
    public const string Write = "orders:write";
    public const string Cancel = "orders:cancel";
    public const string DeliveryAddress = "orders:delivery-address";
    public const string SagaRead = "orders:saga-read";
    public const string List = "orders:list";
}
