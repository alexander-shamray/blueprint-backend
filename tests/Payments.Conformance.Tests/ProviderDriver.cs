using System.Net;
using PspSimulator;

namespace Payments.Conformance.Tests;

/// <summary>
/// The payer's and the provider's own acts, which no route of the protocol makes: a verdict on a payment that
/// waits, and what became of an accepted refund. Optional, since a sandbox may report by itself (ADR-259).
/// </summary>
public interface IProviderDriver
{
    /// <summary>Has the channel report <paramref name="kind"/> for the payment.</summary>
    Task ReportAsync(string reference, string kind, CancellationToken ct);

    /// <summary>Has the channel report <paramref name="kind"/> for the refund it accepted.</summary>
    Task SettleAsync(string reference, Guid refundId, string kind, CancellationToken ct);
}

/// <summary>No driver: the profile's amounts select a sandbox course that reports without being asked.</summary>
public sealed class UndrivenProvider : IProviderDriver
{
    public Task ReportAsync(string reference, string kind, CancellationToken ct) => Task.CompletedTask;

    public Task SettleAsync(string reference, Guid refundId, string kind, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// ADR-249's provider side as the simulator's driver: it reports what the console would, and sends an event it
/// was not answered for again under the same id, as the protocol asks of a sender.
/// </summary>
public sealed class SimulatorDriver(ProviderSide side) : IProviderDriver
{
    private const int Attempts = 5;
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(50);

    public async Task ReportAsync(string reference, string kind, CancellationToken ct)
    {
        OpenedPayment payment = await side.FindAsync(reference, ct)
            ?? throw new ConformanceException($"The simulator's log holds no start that answered {reference}.");
        string eventId = ProviderSide.NewEventId();
        string? reason = kind == ProviderSide.Declined ? "card_declined" : null;

        await DeliverAsync(() => side.ReportAsync(payment, kind, reason, eventId, ct), ct);
        await side.PinReadAsync(payment, kind, ct);
    }

    public async Task SettleAsync(string reference, Guid refundId, string kind, CancellationToken ct)
    {
        AcceptedRefund refund = await side.FindRefundAsync(refundId, ct)
            ?? throw new ConformanceException($"The simulator's log holds no accepted refund {refundId}.");
        string eventId = ProviderSide.NewEventId();

        await DeliverAsync(() => side.ReportRefundAsync(refund, kind, eventId, ct), ct);
        await side.PinRefundAsync(refund, kind, ct);
    }

    // The README's table of answers, as a sender acts on them: 409, 429 and no answer are "send it again".
    private static async Task DeliverAsync(Func<Task<HttpStatusCode>> send, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            HttpStatusCode? answer;
            try
            {
                answer = await send();
            }
            catch (HttpRequestException) when (attempt < Attempts)
            {
                answer = null;
            }

            if (answer == HttpStatusCode.NoContent)
                return;
            bool again = answer is null or HttpStatusCode.Conflict or HttpStatusCode.TooManyRequests;
            if (attempt == Attempts || !again)
                throw new ConformanceException($"The listener answered the simulator's notification {(int?)answer}.");

            await Task.Delay(Pause, ct);
        }
    }
}
