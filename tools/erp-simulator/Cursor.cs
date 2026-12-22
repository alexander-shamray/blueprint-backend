using System.Globalization;

namespace ErpSimulator;

/// <summary>A cursor's two forms: a place among the changes, and a place inside a read of stock.</summary>
internal readonly record struct Cursor(Guid? ReadId, long Position)
{
    // In every cursor, so that one kept across a restart is a 410 and not a wrong place.
    private static readonly string Process = Guid.NewGuid().ToString("N")[..8];

    /// <summary>Where a full read starts.</summary>
    public static readonly Cursor None = new(null, 0);

    public static string OfChange(long position) =>
        string.Create(CultureInfo.InvariantCulture, $"{Process}.{position}");

    public static string OfPage(Guid readId, int offset) =>
        string.Create(CultureInfo.InvariantCulture, $"{Process}.{offset}.{readId:N}");

    /// <summary>Null for one this process never gave.</summary>
    public static Cursor? Read(string text)
    {
        string[] parts = text.Split('.');
        if (parts.Length is not (2 or 3) ||
            parts[0] != Process ||
            !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out long position))
        {
            return null;
        }

        if (parts.Length == 2)
            return new Cursor(null, position);

        return Guid.TryParseExact(parts[2], "N", out Guid readId) ? new Cursor(readId, position) : null;
    }
}
