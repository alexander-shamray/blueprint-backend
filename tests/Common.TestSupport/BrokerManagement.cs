using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DotNet.Testcontainers.Containers;
using Testcontainers.RabbitMq;

namespace Common.TestSupport;

/// <summary>A test broker's state, read over its management HTTP API (§12.4).</summary>
/// <remarks>
/// A <c>rabbitmqctl</c> call boots an Erlang VM, so a polled read goes over HTTP instead. <c>check_permissions.py</c>
/// lets no service account hold a management tag (ADR-036), so one import adds a reader of the harness's own.
/// </remarks>
public sealed class BrokerManagement : IDisposable
{
    /// <summary>The listener the image's management plugin serves, which a fixture's builder binds.</summary>
    public const int Port = 15672;

    /// <summary>One attempt at a broker call; the test's own token never fires.</summary>
    internal static readonly TimeSpan CallBudget = TimeSpan.FromSeconds(30);

    private const string Reader = "ashamray-harness";

    // The default vhost, and the form of a queue read that is current: the statistics' counts lag by seconds.
    private const string Vhost = "%2F";
    private const string Current = "?disable_stats=true&enable_queue_totals=true";

    private readonly HttpClient _client;

    private BrokerManagement(HttpClient client) => _client = client;

    /// <summary>Adds the harness's reader to a started broker and returns once the broker answers it.</summary>
    public static async Task<BrokerManagement> ConnectAsync(RabbitMqContainer broker, CancellationToken ct)
    {
        const string target = "/tmp/harness-reader.json";
        JsonObject definitions = new()
        {
            ["users"] = new JsonArray(new JsonObject
            {
                ["name"] = Reader,
                ["password_hash"] = HashOf($"local-dev-{Reader}"),
                ["hashing_algorithm"] = "rabbit_password_hashing_sha256",
                // The one tag that may read another account's grant.
                ["tags"] = new JsonArray("administrator")
            }),
            ["permissions"] = new JsonArray(new JsonObject
            {
                // Access to the vhost and to nothing in it.
                ["user"] = Reader,
                ["vhost"] = "/",
                ["configure"] = "",
                ["write"] = "",
                ["read"] = ""
            })
        };

        await broker.CopyAsync(Encoding.UTF8.GetBytes(definitions.ToJsonString()), target, ct: ct);

        // Importing again changes nothing, so an attempt abandoned at the budget is safe to make again.
        ExecResult import = await DaemonRetry.RetryBoundedAsync(
            token => broker.ExecAsync(["rabbitmqctl", "import_definitions", target], token),
            CallBudget,
            DaemonRetry.Backoff,
            ct);

        if (import.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Could not add the harness's broker reader (exit {import.ExitCode}). " +
                $"stdout: {import.Stdout} stderr: {import.Stderr}");
        }

        HttpClient client = new()
        {
            BaseAddress = new Uri($"http://{broker.Hostname}:{broker.GetMappedPublicPort(Port)}/api/")
        };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Reader}:local-dev-{Reader}")));
        BrokerManagement management = new(client);

        // The import returns before it is applied, so the reader is refused until it is.
        DateTimeOffset deadline = DateTimeOffset.UtcNow + CallBudget;
        while (true)
        {
            (HttpStatusCode status, _) = await management.SendAsync($"permissions/{Vhost}/{Reader}", ct);
            if (status == HttpStatusCode.OK)
                return management;

            if (DateTimeOffset.UtcNow > deadline)
            {
                client.Dispose();
                throw new TimeoutException($"The harness's broker reader was not applied within {CallBudget}.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(200), ct);
        }
    }

    /// <summary>RabbitMQ's password hash: its salt, then the SHA-256 of salt and password.</summary>
    public static string HashOf(string secret)
    {
        byte[] salt = [1, 2, 3, 4];

        return Convert.ToBase64String([.. salt, .. SHA256.HashData([.. salt, .. Encoding.UTF8.GetBytes(secret)])]);
    }

    /// <summary>Messages a queue holds, ready and unacknowledged, or zero when it does not exist yet.</summary>
    public async Task<int> QueueDepthAsync(string queue, CancellationToken ct)
    {
        JsonNode? row = await ReadAsync($"queues/{Vhost}/{Uri.EscapeDataString(queue)}{Current}", "queue", ct);

        return row is null ? 0 : row["messages"]!.GetValue<int>();
    }

    /// <summary>Every queue on the default vhost with the messages it holds.</summary>
    public async Task<IReadOnlyList<(string Name, int Messages)>> QueuesAsync(CancellationToken ct) =>
    [
        .. (await ListAsync($"queues/{Vhost}{Current}", "queues", ct))
            .Select(row => (Text(row, "name"), row["messages"]!.GetValue<int>()))
    ];

    /// <summary>How many consumers the broker holds on one queue, none before it is declared.</summary>
    public async Task<int> ConsumersAsync(string queue, CancellationToken ct) =>
        (await ListAsync($"consumers/{Vhost}", "consumers", ct))
            .Count(row => row["queue"]!["name"]!.GetValue<string>() == queue);

    /// <summary>Every binding on the default vhost.</summary>
    public async Task<IReadOnlyList<(string Source, string Destination, string Kind)>> BindingsAsync(
        CancellationToken ct) =>
    [
        .. (await ListAsync($"bindings/{Vhost}", "bindings", ct))
            .Select(row => (Text(row, "source"), Text(row, "destination"), Text(row, "destination_type")))
    ];

    /// <summary>One account's grants, none for an account the broker does not hold.</summary>
    public async Task<IReadOnlyList<(string Configure, string Write, string Read)>> PermissionsAsync(
        string user,
        CancellationToken ct) =>
    [
        .. (await ListAsync($"users/{Uri.EscapeDataString(user)}/permissions", "permissions", ct))
            .Select(row => (Text(row, "configure"), Text(row, "write"), Text(row, "read")))
    ];

    public void Dispose() => _client.Dispose();

    private static string Text(JsonNode row, string name) => row[name]!.GetValue<string>();

    private async Task<IReadOnlyList<JsonNode>> ListAsync(string path, string what, CancellationToken ct) =>
        await ReadAsync(path, what, ct) is { } rows ? [.. rows.AsArray().Select(row => row!)] : [];

    // Null for what the broker does not hold; any other refusal throws.
    private async Task<JsonNode?> ReadAsync(string path, string what, CancellationToken ct)
    {
        (HttpStatusCode status, string body) = await SendAsync(path, ct);

        return status switch
        {
            HttpStatusCode.OK => JsonNode.Parse(body),
            HttpStatusCode.NotFound => null,
            _ => throw new InvalidOperationException(
                $"Could not read the broker's {what} (status {(int)status}). body: {body}")
        };
    }

    private Task<(HttpStatusCode Status, string Body)> SendAsync(string path, CancellationToken ct) =>
        DaemonRetry.RetryBoundedAsync(
            async token =>
            {
                using HttpResponseMessage response = await _client.GetAsync(path, token);

                return (response.StatusCode, await response.Content.ReadAsStringAsync(token));
            },
            CallBudget,
            DaemonRetry.Backoff,
            ct);
}
