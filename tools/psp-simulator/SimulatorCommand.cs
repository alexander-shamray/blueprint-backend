using System.Net;
using System.Text.Json;

namespace PspSimulator;

/// <summary>Parses a line, reports the verdict and says what Payments answered, in the exit code too.</summary>
public static class SimulatorCommand
{
    /// <summary>Where the simulator's admin API answers, Compose's published port by default.</summary>
    public const string SimulatorKey = "PSP_SIMULATOR_URL";

    /// <summary>Payments' own host, whose ingress the gateway does not route (ADR-241).</summary>
    public const string PaymentsKey = "PAYMENTS_URL";

    public const string ChannelKey = "PSP_CHANNEL";
    public const string SecretKey = "PSP_NOTIFICATION_SECRET";

    // §14.1's local-development defaults, the values deploy/compose/services/payments.yml gives Payments.
    private const string LocalSimulator = "http://localhost:5190/";
    private const string LocalPayments = "http://localhost:5104/";
    private const string LocalChannel = "default";
    private const string LocalSecret = "local-dev-notification-secret";

    public const int Taken = 0;
    public const int NotTaken = 1;
    public const int Usage = 2;

    private const string UsageText =
        "usage: psp-simulator authorise [--reference <reference>]\n" +
        "       psp-simulator decline [--reference <reference>] [--reason <code>]\n" +
        "       psp-simulator refund-succeeded [--refund <refund id>]\n" +
        "       psp-simulator refund-failed [--refund <refund id>]";

    public static async Task<int> RunAsync(
        string[] args,
        Func<string, string?> environment,
        TextWriter output,
        TextWriter error,
        CancellationToken ct)
    {
        if (Parse(args) is not { } line)
        {
            await error.WriteLineAsync(UsageText);
            return Usage;
        }

        if (Address(environment, SimulatorKey, LocalSimulator) is not { } simulatorAddress
            || Address(environment, PaymentsKey, LocalPayments) is not { } paymentsAddress)
        {
            await error.WriteLineAsync($"{SimulatorKey} and {PaymentsKey} must be absolute http or https addresses.");
            return Usage;
        }

        using HttpClient simulator = new() { BaseAddress = simulatorAddress };
        using HttpClient payments = new() { BaseAddress = paymentsAddress };
        ProviderSide side = new(
            simulator,
            payments,
            Setting(environment, ChannelKey, LocalChannel),
            Setting(environment, SecretKey, LocalSecret));

        return await RunAsync(side, line, output, error, ct);
    }

    /// <summary>The run over a provider side a test builds, so it reaches no environment and no port.</summary>
    public static async Task<int> RunAsync(
        ProviderSide side,
        CommandLine line,
        TextWriter output,
        TextWriter error,
        CancellationToken ct)
    {
        try
        {
            if (line.Kind is ProviderSide.RefundSucceeded or ProviderSide.RefundFailed)
                return await SettleAsync(side, line, output, error, ct);

            if (await side.FindAsync(line.Reference, ct) is not { } payment)
            {
                await error.WriteLineAsync(
                    line.Reference is null
                        ? "The simulator's log holds no start that waits on its payer; " +
                          "open one at an amount ending 03 or 04."
                        : $"The simulator's log holds no start that answered {line.Reference}; a restart empties it.");
                return NotTaken;
            }

            HttpStatusCode answer = await side.ReportAsync(payment, line.Kind, line.Reason, ct);
            string said =
                $"{line.Kind} for {payment.Reference}, {payment.AmountMinor} {payment.Currency}: {(int)answer}";
            if (answer == HttpStatusCode.NoContent)
            {
                await output.WriteLineAsync($"{said}, taken.");
                await PinAsync(side, payment, line.Kind, error, ct);
                return Taken;
            }

            await error.WriteLineAsync($"{said}, {Meaning(answer)}");
            return NotTaken;
        }
        catch (Exception e) when (Unanswered(e, ct))
        {
            await error.WriteLineAsync($"No answer: {e.Message}");
            return NotTaken;
        }
    }

    // ADR-258: an accepted refund's verdict, which the mappings cannot send; the caller catches a peer's silence.
    private static async Task<int> SettleAsync(
        ProviderSide side,
        CommandLine line,
        TextWriter output,
        TextWriter error,
        CancellationToken ct)
    {
        if (await side.FindRefundAsync(line.Refund, ct) is not { } refund)
        {
            await error.WriteLineAsync(
                line.Refund is null
                    ? "The simulator's log holds no refund it answered accepted; " +
                      "refund a payment opened at an amount ending 08."
                    : $"The simulator's log holds no accepted refund {line.Refund}; a restart empties it.");
            return NotTaken;
        }

        HttpStatusCode answer = await side.ReportRefundAsync(refund, line.Kind, ct);
        string said =
            $"{line.Kind} for refund {refund.RefundId} of {refund.Reference}, " +
            $"{refund.AmountMinor} {refund.Currency}: {(int)answer}";
        if (answer != HttpStatusCode.NoContent)
        {
            await error.WriteLineAsync($"{said}, {Meaning(answer)}");
            return NotTaken;
        }

        await output.WriteLineAsync($"{said}, taken.");
        await PinAsync(() => side.PinRefundAsync(refund, line.Kind, ct), error, ct);
        return Taken;
    }

    // Payments took the event whatever becomes of the pin, so a failed pin is said and the exit stays 0.
    private static Task PinAsync(
        ProviderSide side,
        OpenedPayment payment,
        string kind,
        TextWriter error,
        CancellationToken ct) =>
        PinAsync(() => side.PinReadAsync(payment, kind, ct), error, ct);

    private static async Task PinAsync(Func<Task> pin, TextWriter error, CancellationToken ct)
    {
        try
        {
            await pin();
        }
        catch (Exception e) when (Unanswered(e, ct))
        {
            await error.WriteLineAsync($"The simulator's read was not pinned: {e.Message}");
        }
    }

    /// <summary>The verdict and its options, or null for a line this command does not take.</summary>
    public static CommandLine? Parse(string[] args)
    {
        string? kind = args.Length == 0
            ? null
            : args[0] switch
            {
                "authorise" => ProviderSide.Authorised,
                "decline" => ProviderSide.Declined,
                "refund-succeeded" => ProviderSide.RefundSucceeded,
                "refund-failed" => ProviderSide.RefundFailed,
                _ => null
            };
        if (kind is null)
            return null;

        bool settles = kind is ProviderSide.RefundSucceeded or ProviderSide.RefundFailed;
        string? reference = null;
        string? reason = null;
        Guid? refund = null;
        for (int i = 1; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                return null;

            switch (args[i])
            {
                case "--reference" when reference is null && !settles:
                    reference = args[i + 1];
                    break;
                case "--refund" when refund is null && settles && Guid.TryParse(args[i + 1], out Guid id):
                    refund = id;
                    break;
                case "--reason" when reason is null && kind == ProviderSide.Declined:
                    reason = args[i + 1];
                    break;
                default:
                    return null;
            }
        }

        return new CommandLine(kind, reference, reason, refund);
    }

    // docs/protocols/payment-provider.md's table of answers, as a sender reads them.
    private static string Meaning(HttpStatusCode answer) =>
        answer switch
        {
            HttpStatusCode.Unauthorized => "refused; check the secret and the clock.",
            HttpStatusCode.Conflict => "Payments does not hold the reference yet; send it again later.",
            HttpStatusCode.TooManyRequests => "the window is spent; send it again later.",
            _ => "not taken."
        };

    private static Uri? Address(Func<string, string?> environment, string key, string local) =>
        Uri.TryCreate(Setting(environment, key, local).TrimEnd('/') + "/", UriKind.Absolute, out Uri? address)
        && (address.Scheme == Uri.UriSchemeHttp || address.Scheme == Uri.UriSchemeHttps)
            ? address
            : null;

    // What a peer that is down, slow or not the simulator raises; a cancellation the caller asked for is not one.
    private static bool Unanswered(Exception e, CancellationToken ct) =>
        e is HttpRequestException or JsonException or InvalidOperationException
        || (e is OperationCanceledException && !ct.IsCancellationRequested);

    private static string Setting(Func<string, string?> environment, string key, string local) =>
        environment(key) is { Length: > 0 } value ? value : local;
}

/// <summary>A verdict to report on the start that answered <see cref="Reference"/>, or the newest waiting.</summary>
/// <remarks>A refund's verdict names <see cref="Refund"/> instead, or takes the newest accepted (ADR-258).</remarks>
public sealed record CommandLine(string Kind, string? Reference, string? Reason, Guid? Refund = null);
