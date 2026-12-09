using System.Collections.Concurrent;
using Catalog.Application.Products;

namespace Catalog.TestSupport;

/// <summary>The object store, stood in for (ADR-106): what a test uploaded, and what an attach did with it.</summary>
/// <remarks>
/// The S3 adapter is tested against a real store in <c>Platform.IntegrationTests</c> (ADR-106); a handler or
/// endpoint test needs the port's answers and not a server, so it stages the answer here.
/// </remarks>
public sealed class FakeProductImageStore : IProductImageStore
{
    /// <summary>The public base a fake attach builds its URL from; <c>.test</c> never resolves.</summary>
    public const string PublicBase = "https://images.test";

    private readonly ConcurrentDictionary<string, ImageAttachOutcome> _uploads = new();

    private readonly ConcurrentDictionary<string, AttachGate> _gates = new();

    /// <summary>The copies made, in order: source key, destination key and the type the handler asked for.</summary>
    public ConcurrentQueue<(string Source, string Destination, string ContentType)> Copies { get; } = new();

    /// <summary>Forgets every upload and copy, since one host serves a whole collection of tests.</summary>
    public void Reset()
    {
        _uploads.Clear();
        _gates.Clear();
        Copies.Clear();
    }

    /// <summary>Holds the next attach of <paramref name="key"/> until the test opens the gate it returns.</summary>
    /// <remarks>So a test can keep one write inside its transaction while a second starts (ADR-300).</remarks>
    public AttachGate Hold(string key) => _gates[key] = new AttachGate();

    /// <summary>Stages an object at <paramref name="key"/> that the next attach finds, or finds wanting.</summary>
    public void Upload(string key, ImageAttachOutcome outcome = ImageAttachOutcome.Attached) =>
        _uploads[key] = outcome;

    public async Task<ImageAttachment> AttachAsync(
        string sourceKey,
        string destinationKey,
        string contentType,
        CancellationToken ct)
    {
        if (_gates.TryRemove(sourceKey, out AttachGate? gate))
        {
            gate.Reached.SetResult();
            await gate.Opened.Task.WaitAsync(ct);
        }

        if (!_uploads.TryGetValue(sourceKey, out ImageAttachOutcome outcome))
            return new ImageAttachment(ImageAttachOutcome.NotUploaded);

        if (outcome != ImageAttachOutcome.Attached)
            return new ImageAttachment(outcome);

        Copies.Enqueue((sourceKey, destinationKey, contentType));
        return new ImageAttachment(ImageAttachOutcome.Attached, $"{PublicBase}/{destinationKey}");
    }
}

/// <summary>An attach <see cref="FakeProductImageStore.Hold"/> keeps: reached as it waits, then opened.</summary>
public sealed class AttachGate
{
    public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Opened { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}
