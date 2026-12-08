namespace Privacy.Domain.ErasureRequests;

/// <summary>Whose data a request is about, which decides who is asked; stored by name, not by number (§7.2).</summary>
/// <remarks>One person may be both, and a request for one kind leaves the other's data alone (ADR-276).</remarks>
public enum SubjectKind
{
    /// <summary>Somebody who buys.</summary>
    Customer,

    /// <summary>Somebody the adopter employs, a courier or a packer.</summary>
    Worker,
}
