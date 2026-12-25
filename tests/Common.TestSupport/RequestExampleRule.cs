using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Common.Web;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Common.TestSupport;

/// <summary>Each body a host's endpoint binds has an example that holds, and its document carries it.</summary>
/// <remarks>Holds: of the bound type, through the host's serialiser, past its validators, and no 4xx from its endpoint
/// (<see cref="RefusedAsync"/>), since an example the endpoint refuses is worse than none.</remarks>
public static class RequestExampleRule
{
    private const int SideBySide = 6;
    private const string AskedHeader = "X-Request-Example-Rule";

    private static readonly string[] Verbs = ["get", "put", "post", "delete", "options", "head", "patch", "trace"];

    /// <summary>The endpoints that bind a request body, which the rule asks an example of.</summary>
    public static IReadOnlyList<Endpoint> Bodied(IEnumerable<Endpoint> endpoints) =>
        [.. endpoints.Where(endpoint => BodyOf(endpoint) is not null)];

    /// <summary>Each bodied endpoint with no example, or one that does not hold, as a sentence naming it.</summary>
    public static IReadOnlyList<string> Offenders(IEnumerable<Endpoint> endpoints, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);

        JsonSerializerOptions json = services.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
        using IServiceScope scope = services.CreateScope();
        List<string> offenders = [];

        foreach (Endpoint endpoint in Bodied(endpoints))
        {
            string name = NameOf(endpoint);
            Type body = BodyOf(endpoint)!;
            object? example = endpoint.Metadata.GetMetadata<RequestExampleMetadata>()?.Example;

            if (example is null)
            {
                offenders.Add($"{name} binds a {body.Name} and declares no example: add .WithRequestExample(...)");
                continue;
            }

            if (example.GetType() != body)
            {
                offenders.Add($"{name} binds a {body.Name} and its example is a {example.GetType().Name}");
                continue;
            }

            object read = JsonSerializer.Deserialize(JsonSerializer.Serialize(example, body, json), body, json)!;

            offenders.AddRange(
                scope.ServiceProvider
                    .GetServices(typeof(IValidator<>).MakeGenericType(body))
                    .Cast<IValidator>()
                    .SelectMany(validator => validator.Validate(new ValidationContext<object>(read)).Errors)
                    .Select((ValidationFailure failure) =>
                        $"{name}'s example fails its validator at {failure.PropertyName}: {failure.ErrorMessage}"));
        }

        return offenders;
    }

    /// <summary>Registers the probe <see cref="RefusedAsync"/> reads, a validator of every type.</summary>
    public static void ObserveValidation(IServiceCollection services) =>
        services
            .AddHttpContextAccessor()
            .AddSingleton<ValidatorArrivals>()
            .AddTransient(typeof(IValidator<>), typeof(ArrivalProbe<>));

    /// <summary>Each bodied endpoint that refuses its own example, or answers it short of a validator.</summary>
    /// <remarks>A 4xx is a refusal, from a validator of the built command, a handler's parse, the route or policy. Any
    /// other outcome must reach a validator, since a 5xx or a wait could come from in front of validation;
    /// past it, idempotency waits on what the host cannot reach (§6.3).</remarks>
    public static async Task<IReadOnlyList<string>> RefusedAsync(
        IServiceProvider services,
        HttpClient client,
        Action<HttpRequestMessage> authenticate,
        TimeSpan budget,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(authenticate);

        ValidatorArrivals arrivals = services.GetService<ValidatorArrivals>() ??
            throw new InvalidOperationException("RefusedAsync reads a probe: register ObserveValidation on the host");
        RouteEndpoint[] endpoints =
            [.. Bodied(services.GetRequiredService<EndpointDataSource>().Endpoints).OfType<RouteEndpoint>()];
        string?[] offenders = new string?[endpoints.Length];

        // Most of these wait their whole budget out, so one at a time a host pays it once an endpoint.
        await Parallel.ForAsync(
            0,
            endpoints.Length,
            new ParallelOptions { MaxDegreeOfParallelism = SideBySide, CancellationToken = ct },
            async (index, token) =>
                offenders[index] = await RefusalAsync(endpoints[index], arrivals, client, authenticate, budget, token));

        return [.. offenders.OfType<string>()];
    }

    private static async Task<string?> RefusalAsync(
        RouteEndpoint endpoint,
        ValidatorArrivals arrivals,
        HttpClient client,
        Action<HttpRequestMessage> authenticate,
        TimeSpan budget,
        CancellationToken ct)
    {
        if (endpoint.Metadata.GetMetadata<RequestExampleMetadata>()?.Example is not { } example)
            return null;

        using HttpRequestMessage request = new(
            new HttpMethod(endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods[0]),
            new Uri(PathOf(endpoint.RoutePattern), UriKind.Relative));
        request.Content = JsonContent.Create(example, example.GetType());
        authenticate(request);

        string asked = Guid.CreateVersion7().ToString();
        request.Headers.Add(AskedHeader, asked);

        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(budget);
        string answer;

        try
        {
            using HttpResponseMessage response = await client.SendAsync(request, deadline.Token);

            if ((int)response.StatusCode is >= 400 and < 500)
                return $"{NameOf(endpoint)} refuses its own example with {(int)response.StatusCode}";

            answer = $"answers its own example with {(int)response.StatusCode}";
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            answer = string.Create(
                CultureInfo.InvariantCulture,
                $"gives its own example no answer within {budget.TotalSeconds}s");
        }

        return arrivals.Reached(asked) ? null : $"{NameOf(endpoint)} {answer} and never reaches a validator";
    }

    /// <summary>Every operation a served document gives a request body, as <c>METHOD path</c>.</summary>
    public static IReadOnlyList<string> Bodies(JsonDocument document) =>
        [.. Operations(document).Where(op => op.Body is not null).Select(op => op.Name)];

    /// <summary>Every operation a served document gives a request body whose media types carry no example.</summary>
    public static IReadOnlyList<string> Unexampled(JsonDocument document) =>
    [
        .. Operations(document)
            .Where(op => op.Body is { } body && body.GetProperty("content").EnumerateObject().Any(LacksAnExample))
            .Select(op => op.Name)
    ];

    private static bool LacksAnExample(JsonProperty media) => !media.Value.TryGetProperty("example", out _);

    private static IEnumerable<(string Name, JsonElement? Body)> Operations(JsonDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        foreach (JsonProperty path in document.RootElement.GetProperty("paths").EnumerateObject())
        {
            foreach (JsonProperty operation in path.Value.EnumerateObject().Where(p => Verbs.Contains(p.Name)))
            {
                yield return (
                    $"{operation.Name.ToUpperInvariant()} {path.Name}",
                    operation.Value.TryGetProperty("requestBody", out JsonElement body) ? body : null);
            }
        }
    }

    private static string NameOf(Endpoint endpoint) =>
        endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName ?? endpoint.DisplayName ?? "unnamed";

    private static string PathOf(RoutePattern pattern) =>
        "/" + string.Join("/", pattern.PathSegments.Select(segment => string.Concat(segment.Parts.Select(TextOf))));

    // A parameter takes one GUID, the only type a bodied route here constrains one to; another is the route's 404.
    private static string TextOf(RoutePatternPart part) =>
        part switch
        {
            RoutePatternLiteralPart literal => literal.Content,
            RoutePatternSeparatorPart separator => separator.Content,
            _ => "0199b0c4-0000-7000-8000-000000000001"
        };

    // The body a minimal API binds, which is what puts a request body in the operation.
    private static Type? BodyOf(Endpoint endpoint) =>
        endpoint.Metadata.GetMetadata<IAcceptsMetadata>()?.RequestType;

    /// <summary>Which requests have reached a validator on the host this is registered on.</summary>
    private sealed class ValidatorArrivals(IHttpContextAccessor accessor)
    {
        private readonly ConcurrentDictionary<string, bool> reached = new();

        public bool Reached(string asked) => reached.ContainsKey(asked);

        public void Arrive()
        {
            if (accessor.HttpContext?.Request.Headers[AskedHeader].ToString() is { Length: > 0 } asked)
                reached[asked] = true;
        }
    }

    // No rules: it only records, beside the command's own validators, so it changes no verdict.
    private sealed class ArrivalProbe<T>(ValidatorArrivals arrivals) : AbstractValidator<T>
    {
        public override ValidationResult Validate(ValidationContext<T> context)
        {
            arrivals.Arrive();
            return base.Validate(context);
        }

        public override Task<ValidationResult> ValidateAsync(
            ValidationContext<T> context,
            CancellationToken cancellation = default)
        {
            arrivals.Arrive();
            return base.ValidateAsync(context, cancellation);
        }
    }
}
