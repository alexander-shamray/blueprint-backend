namespace Exchange.Application.Connector;

/// <summary>The connector gave no answer, or one the protocol does not have; the page is asked for again.</summary>
public sealed class ConnectorFaultException(string message, Exception? inner = null) : Exception(message, inner);
