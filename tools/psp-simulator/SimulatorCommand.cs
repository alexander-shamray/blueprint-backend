using System.Net;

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
        "       psp-simulator decline [--reference <reference>] [--reason <code>]";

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

        using HttpClient simulator = new() { BaseAddress = Address(environment, SimulatorKey, LocalSimulator) };
        using HttpClient payments = new() { BaseAddress = Address(environment, PaymentsKey, LocalPayments) };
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
        catch (HttpRequestException e)
        {
            await error.WriteLineAsync($"No answer: {e.Message}");
            return NotTaken;
        }
    }

    // Payments took the event whatever becomes of the pin, so a failed pin is said and the exit stays 0.
    private static async Task PinAsync(
        ProviderSide side,
        OpenedPayment payment,
        string kind,
        TextWriter error,
        CancellationToken ct)
    {
        try
        {
            await side.PinReadAsync(payment, kind, ct);
        }
        catch (HttpRequestException e)
        {
            await error.WriteLineAsync($"The simulator's read was not pinned: {e.Message}");
        }
    }

    /// <summary>The verdict and its two options, or null for a line this command does not take.</summary>
    public static CommandLine? Parse(string[] args)
    {
        if (args.Length == 0 || args[0] switch { "authorise" => false, "decline" => false, _ => true })
            return null;

        string kind = args[0] == "authorise" ? ProviderSide.Authorised : ProviderSide.Declined;
        string? reference = null;
        string? reason = null;
        for (int i = 1; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                return null;

            switch (args[i])
            {
                case "--reference" when reference is null:
                    reference = args[i + 1];
                    break;
                case "--reason" when reason is null && kind == ProviderSide.Declined:
                    reason = args[i + 1];
                    break;
                default:
                    return null;
            }
        }

        return new CommandLine(kind, reference, reason);
    }

    // docs/protocols/README.md's table of answers, as a sender reads them.
    private static string Meaning(HttpStatusCode answer) =>
        answer switch
        {
            HttpStatusCode.Unauthorized => "refused; check the secret and the clock.",
            HttpStatusCode.Conflict => "Payments does not hold the reference yet; send it again later.",
            HttpStatusCode.TooManyRequests => "the window is spent; send it again later.",
            _ => "not taken."
        };

    private static Uri Address(Func<string, string?> environment, string key, string local) =>
        new(Setting(environment, key, local).TrimEnd('/') + "/");

    private static string Setting(Func<string, string?> environment, string key, string local) =>
        environment(key) is { Length: > 0 } value ? value : local;
}

/// <summary>A verdict to report on the start that answered <see cref="Reference"/>, or the newest waiting.</summary>
public sealed record CommandLine(string Kind, string? Reference, string? Reason);
