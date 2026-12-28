using Common.Application;
using Grpc.Core;
using Grpc.Net.ClientFactory;
using Microsoft.AspNetCore.Http.HttpResults;
using Ordering.Purchases.V1;

namespace Web.Bff.Assistant;

/// <summary>The scan of a customer's fridge, a frame at a time, at <c>/v1/assistant/scans</c> (ADR-369).</summary>
/// <remarks>
/// Mapped only with <see cref="AssistantOptions.PhotoScan"/> on, so otherwise each path is a 404. A frame's bytes live
/// in the request that brought them and are written nowhere.
/// </remarks>
public static class PhotoScanEndpoints
{
    /// <summary>The largest frame, under the gateway's own ceiling (§10.1).</summary>
    public const int MaxFrameBytes = 768 * 1024;

    /// <summary>A frame's time to arrive, so a slow sender neither keeps its place nor eats the model's time.
    /// </summary>
    /// <remarks>With <see cref="FrameReader.ReadTimeout"/> it is inside <c>ServiceOptions.OperationTimeout</c>
    /// (§9.7).</remarks>
    public static readonly TimeSpan UploadTimeout = TimeSpan.FromSeconds(4);

    /// <summary>The one format a frame may have, which <see cref="CleanJpeg"/> can rid of its metadata.</summary>
    public const string FrameType = "image/jpeg";

    /// <summary>The 409's <c>code</c> for a frame sent while the customer's last one is in hand (§10.5).</summary>
    public const string FrameRunningCode = "assistant.frame_running";

    /// <summary>The 409's <c>code</c> once a scan has taken every frame it may.</summary>
    public const string ScanSpentCode = "assistant.scan_spent";

    /// <summary>The 429's <c>code</c> while the host holds as many scans, or takes in or reads as many
    /// frames, as it may.</summary>
    public const string ScansFullCode = "assistant.scans_full";

    /// <summary>The 503's <c>code</c> for a frame the provider gave no usable answer to.</summary>
    public const string FrameUnreadCode = "assistant.frame_unread";

    /// <summary>The rate limiter policy on a scan's frames.</summary>
    public const string FramePolicy = "assistant-frame";

    internal static void MapPhotoScan(this RouteGroupBuilder group, AssistantSpend spend, string notice)
    {
        group.MapGet(
            "/scans",
            () => new ScanTerms(notice, FrameType, MaxFrameBytes, PhotoScan.MaxFrames));

        group
            .MapPost(
                "/scans",
                async Task<Results<Ok<ScanOpened>, ProblemHttpResult, ValidationProblem>> (
                    OpenScan? request,
                    HttpContext context,
                    ICurrentUser user,
                    PhotoScans scans,
                    TurnCredential credential,
                    GrpcClientFactory clients,
                    CancellationToken ct) =>
                {
                    if (request?.Locale is not { } locale || AssistantEndpoints.BadLocale(locale))
                        return AssistantEndpoints.NotValid("locale", AssistantEndpoints.LocaleWhy);

                    // A subject that is not a GUID holds no scan, as it holds no conversation (§11.4).
                    if (!user.TryGetId(out Guid customer))
                        return Unknown("");

                    if (AssistantEndpoints.Spent(spend, user) is { } spent)
                        return spent;

                    // The customer's own token, for this one call, as a turn's read of the same list has it (ADR-365).
                    (RegularPurchasesRead read, IReadOnlyList<RegularProduct> regular) = await credential.Under(
                        context.Request.Headers.Authorization.FirstOrDefault(),
                        () => RegularAsync(clients, ct));

                    return scans.Open(customer, locale, read, regular) is { } scan
                        ? TypedResults.Ok(new ScanOpened(scan.Id, read, scan.ExpiresAt))
                        : Full("No scan can be opened while the host holds as many as it may; try again later.");
                })
            .RequireRateLimiting(AssistantEndpoints.StartPolicy);

        group
            .MapPost(
                "/scans/{id}/frames",
                async Task<Results<Ok<ScanView>, ProblemHttpResult, ValidationProblem>> (
                    string id,
                    HttpContext context,
                    ICurrentUser user,
                    PhotoScans scans,
                    FrameReader reader,
                    TimeProvider time,
                    CancellationToken ct) =>
                {
                    if (!user.TryGetId(out Guid customer))
                        return Unknown(id);

                    if (AssistantEndpoints.Spent(spend, user) is { } spent)
                        return spent;

                    FrameStart start = scans.TryBegin(customer, id, out PhotoScan? scan);

                    if (start != FrameStart.Started)
                        return Refused(start, id);

                    using CancellationTokenSource late = new(UploadTimeout, time);
                    using CancellationTokenSource either =
                        CancellationTokenSource.CreateLinkedTokenSource(ct, late.Token);

                    try
                    {
                        // A raw body, not a form, whose files the framework spools to disk.
                        if (await BodyAsync(context.Request, either.Token) is not { } body)
                        {
                            return TypedResults.Problem(
                                statusCode: StatusCodes.Status413PayloadTooLarge,
                                title: "Frame too large",
                                detail: $"A frame holds at most {MaxFrameBytes} bytes.");
                        }

                        if (CleanJpeg.Of(body.Span) is not { } jpeg)
                            return AssistantEndpoints.NotValid("frame", "A frame is the bytes of one whole JPEG.");

                        if (!scans.TryRead(scan!))
                            return HostBusy();

                        return await reader.ReadAsync(scan!, jpeg, ct) is { } report
                            ? TypedResults.Ok(scan!.Add(report))
                            : TypedResults.Problem(
                                statusCode: StatusCodes.Status503ServiceUnavailable,
                                title: "Frame not read",
                                detail: "The assistant could not read this frame; send another.",
                                extensions: Code(FrameUnreadCode));
                    }
                    catch (OperationCanceledException e) when (e.CancellationToken == either.Token &&
                        !ct.IsCancellationRequested)
                    {
                        return TypedResults.Problem(
                            statusCode: StatusCodes.Status408RequestTimeout,
                            title: "Frame too slow",
                            detail: "The frame did not arrive in time; send a smaller one.");
                    }
                    finally
                    {
                        scans.End(scan!);
                    }
                })
            .WithMetadata(new AssistantEndpoints.BodyLimit(MaxFrameBytes))
            .RequireRateLimiting(FramePolicy);

        group.MapDelete(
            "/scans/{id}",
            Results<NoContent, ProblemHttpResult> (string id, ICurrentUser user, PhotoScans scans) =>
                user.TryGetId(out Guid customer) && scans.Close(customer, id)
                    ? TypedResults.NoContent()
                    : Unknown(id));
    }

    // A scan without the list still finds products, so Ordering's outage is said and is no refusal.
    private static async Task<(RegularPurchasesRead, IReadOnlyList<RegularProduct>)> RegularAsync(
        GrpcClientFactory clients,
        CancellationToken ct)
    {
        try
        {
            IReadOnlyList<RegularProduct>? named = await RegularPurchaseList.NamedAsync(
                clients.CreateClient<RegularPurchases.RegularPurchasesClient>(RegularPurchasesHop.ClientName),
                ct);

            return named is null ? (RegularPurchasesRead.SwitchedOff, []) : (RegularPurchasesRead.Read, named);
        }
        catch (Exception e) when (e is not OperationCanceledException && !ct.IsCancellationRequested)
        {
            return (RegularPurchasesRead.Unavailable, []);
        }
    }

    // Null for a body past the limit, which the server's own refuses first where it has one.
    private static async Task<ReadOnlyMemory<byte>?> BodyAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength > MaxFrameBytes)
            return null;

        byte[] buffer = new byte[MaxFrameBytes + 1];
        int read = await request.Body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct);

        // Typed, because a bare null converts to an empty memory and not to none.
        return read > MaxFrameBytes ? (ReadOnlyMemory<byte>?)null : buffer.AsMemory(0, read);
    }

    private static ProblemHttpResult Refused(FrameStart start, string id) => start switch
    {
        FrameStart.Running => TypedResults.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "A frame is being read",
            detail: "Wait for its answer, then send the camera's latest frame.",
            extensions: Code(FrameRunningCode)),
        FrameStart.Spent => TypedResults.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "The scan is over",
            detail: $"A scan takes at most {PhotoScan.MaxFrames} frames; open another to go on.",
            extensions: Code(ScanSpentCode)),
        FrameStart.Busy => HostBusy(),
        _ => Unknown(id)
    };

    private static ProblemHttpResult HostBusy() =>
        Full("The host is taking as many frames as it may; send another shortly.");

    private static ProblemHttpResult Full(string detail) =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status429TooManyRequests,
            title: "Too many scans",
            detail: detail,
            extensions: Code(ScansFullCode));

    // Another customer's scan answers as an unknown one does, so an id reveals nothing (§10.7).
    private static ProblemHttpResult Unknown(string id) =>
        TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "No such scan", detail: id);

    private static Dictionary<string, object?> Code(string code) => new() { ["code"] = code };
}

/// <summary>What a client shows before the camera opens: what happens to a photo, and what a frame may be.</summary>
public sealed record ScanTerms(string Notice, string FrameType, int MaxFrameBytes, int MaxFrames);

/// <summary>The language the products are named in, a BCP 47 tag.</summary>
public sealed record OpenScan(string? Locale);

public sealed record ScanOpened(string Id, RegularPurchasesRead RegularPurchases, DateTimeOffset ExpiresAt);
