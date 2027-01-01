using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using PspSimulator;

namespace Payments.Conformance.Tests;

/// <summary>One request a channel made to the listener, as it arrived and as it was answered.</summary>
public sealed record Delivery(
    bool Authentic,
    string? Stamp,
    DateTimeOffset ReceivedAt,
    JsonElement? Body,
    int Answered)
{
    public string? Text(string name) =>
        Body is { } body && body.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public string? Reference => Text("reference");

    public string? EventId => Text("eventId");
}

/// <summary>How the listener treats the first delivery about the payment it is armed for.</summary>
public enum Fault
{
    None,

    /// <summary>Answered 409, the ingress's "send it again later".</summary>
    Refuse,

    /// <summary>Read and then cut off with no answer, as a lost answer is.</summary>
    Drop
}

/// <summary>
/// Payments' notification ingress as a channel sees it (ADR-241): the route, the signature check under the
/// channel's secret and the answers of <c>docs/protocols/payment-provider.md</c>, keeping every request for the checks.
/// </summary>
public sealed class NotificationListener : IAsyncDisposable
{
    private const int MaxBodyBytes = 64 * 1024;

    private readonly WebApplication _app;
    private readonly string _channel;
    private readonly string _secret;
    private readonly Lock _gate = new();
    private readonly List<Delivery> _deliveries = [];
    private Fault _armed;
    private string? _target;
    private TaskCompletionSource _named = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private NotificationListener(WebApplication app, string channel, string secret)
    {
        _app = app;
        _channel = channel;
        _secret = secret;
    }

    /// <summary>Where a caller on this machine reaches the listener.</summary>
    public Uri Address { get; private set; } = new("http://127.0.0.1/");

    public static async Task<NotificationListener> StartAsync(string url, string channel, string secret)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls(url);
        builder.Logging.ClearProviders();
        WebApplication app = builder.Build();
        NotificationListener listener = new(app, channel, secret);
        app.MapPost("/v1/payments/notifications/{channel}", listener.ReceiveAsync);
        await app.StartAsync();

        // The port the system gave, on loopback: a wildcard address is one to listen on, not to call.
        UriBuilder bound = new(app.Urls.First());
        if (bound.Host is "0.0.0.0" or "[::]" or "+" or "*")
            bound.Host = "127.0.0.1";
        listener.Address = bound.Uri;

        return listener;
    }

    /// <summary>Every request so far, the unsigned ones among them.</summary>
    public IReadOnlyList<Delivery> Deliveries
    {
        get
        {
            lock (_gate)
                return [.. _deliveries];
        }
    }

    /// <summary>The signed requests about <paramref name="reference"/>, in the order they came.</summary>
    public IReadOnlyList<Delivery> About(string reference) =>
        [.. Deliveries.Where(d => d.Authentic && d.Reference == reference)];

    /// <summary>Makes the next signed delivery about <paramref name="reference"/> meet the fault.</summary>
    /// <remarks>ADR-259: by reference, so a late report of an earlier check's payment is not taken for it.</remarks>
    public void Arm(Fault fault, string reference)
    {
        lock (_gate)
        {
            (_armed, _target) = (fault, reference);
            _named.TrySetResult();
        }
    }

    /// <summary>For a fault, holds each signed delivery until the payment about to be opened has a reference.</summary>
    /// <remarks>ADR-259: a channel that reports unasked may deliver before its start is answered.</remarks>
    public void Await(Fault fault)
    {
        lock (_gate)
        {
            (_armed, _target) = (fault, null);
            _named.TrySetResult();
            _named = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /// <summary>Takes back an arming a failed check left, which would meet nothing but is not this check's.</summary>
    public void Disarm()
    {
        lock (_gate)
        {
            (_armed, _target) = (Fault.None, null);
            _named.TrySetResult();
        }
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    private async Task<IResult> ReceiveAsync(HttpContext context, string channel)
    {
        using MemoryStream buffer = new();
        await context.Request.Body.CopyToAsync(buffer, context.RequestAborted);
        byte[] body = buffer.ToArray();
        string?[] stamps = [.. context.Request.Headers[NotificationSigner.TimestampHeader]];
        string?[] signatures = [.. context.Request.Headers[NotificationSigner.SignatureHeader]];

        // Each header once, as the README's receiver has it; the window is the checks' to judge.
        bool signed = channel == _channel
            && body.Length <= MaxBodyBytes
            && stamps is [{ } stamp]
            && signatures is [{ } signature]
            && CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(NotificationSigner.Sign(_secret, stamp, body)),
                Encoding.ASCII.GetBytes(signature));

        JsonElement? parsed = signed ? Object(body) : null;
        Task held = Task.CompletedTask;
        lock (_gate)
        {
            if (signed && _armed != Fault.None && _target is null)
                held = _named.Task;
        }

        await held.WaitAsync(context.RequestAborted);
        Fault fault = Fault.None;
        lock (_gate)
        {
            string? reference = parsed is { } known && known.TryGetProperty("reference", out JsonElement named)
                && named.ValueKind == JsonValueKind.String
                    ? named.GetString()
                    : null;
            if (_armed != Fault.None && reference is not null && reference == _target)
                (fault, _armed, _target) = (_armed, Fault.None, null);

            int answered = !signed
                ? StatusCodes.Status401Unauthorized
                : fault switch
                {
                    Fault.Refuse => StatusCodes.Status409Conflict,
                    Fault.Drop => 0,
                    _ => StatusCodes.Status204NoContent
                };
            _deliveries.Add(
                new Delivery(signed, stamps.FirstOrDefault(), DateTimeOffset.UtcNow, parsed, answered));

            if (fault == Fault.Drop)
            {
                context.Abort();
                return Results.Empty;
            }

            return Results.StatusCode(answered);
        }
    }

    private static JsonElement? Object(byte[] body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);

            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            // Signed and not JSON: kept with no body, and the check that reads it says so.
            return null;
        }
    }
}
