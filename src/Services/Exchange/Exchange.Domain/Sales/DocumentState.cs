namespace Exchange.Domain.Sales;

public enum DocumentState
{
    /// <summary>To be sent, or sent with no answer yet.</summary>
    Queued,

    Accepted,

    /// <summary>Never sent again; a person resends or closes it.</summary>
    Refused,

    /// <summary>Sent again under another number, so this one is void.</summary>
    Replaced,

    /// <summary>Dealt with at the source by hand, or refused for an order that was cancelled.</summary>
    Closed
}
