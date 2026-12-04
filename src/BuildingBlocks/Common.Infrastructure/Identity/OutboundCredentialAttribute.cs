namespace Common.Infrastructure.Identity;

/// <summary>Marks a handler that puts a credential on an outbound call: this host's own (§11.5), or its
/// caller's (ADR-117).</summary>
/// <remarks>Read by ADR-231's composite host alone, which runs a client's handlers so marked, and no other of
/// that client's, in front of a call it answers in process; a host on its own reads it nowhere.</remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class OutboundCredentialAttribute : Attribute;
