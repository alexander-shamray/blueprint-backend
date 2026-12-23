namespace Receipts.Api;

/// <summary>Receipts' permission vocabulary (§11.4).</summary>
public static class ReceiptsPermissions
{
    /// <summary>Reads any order's receipts, and why one was refused (ADR-366).</summary>
    public const string Admin = "receipts:admin";
}
