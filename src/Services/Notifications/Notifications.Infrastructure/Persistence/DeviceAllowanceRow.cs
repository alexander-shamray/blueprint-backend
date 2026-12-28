namespace Notifications.Infrastructure.Persistence;

/// <summary>Mapped only so <c>migrations add</c> emits <see cref="SqlDeviceStore"/>'s second table (ADR-426).</summary>
internal sealed class DeviceAllowanceRow
{
    public Guid SubjectId { get; set; }
    public DateTimeOffset WindowStartedAt { get; set; }
    public int Installations { get; set; }
}
