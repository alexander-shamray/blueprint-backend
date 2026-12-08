namespace Notifications.Application.Contacts;

/// <summary>ADR-052's read of a customer's contact from Keycloak, the one place it is held.</summary>
/// <remarks>A fault throws, and a refused credential throws <see cref="ContactSourceRefusedException"/>.</remarks>
public interface IContactSource
{
    Task<ContactLookup> GetAsync(Guid customerId, CancellationToken ct);
}
