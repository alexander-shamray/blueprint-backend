using System.Threading.RateLimiting;
using Common.Application;
using Common.Assistant.Providers;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Web.Bff.Assistant;

public static class DependencyInjection
{
    /// <summary>ADR-151's assistant: options, tools, runtime, and the per-customer limits (ADR-204).</summary>
    /// <remarks>
    /// The provider is a factory registration, so nothing of it is built until the runtime asks, which it does only
    /// when <c>Assistant:Provider</c> names one (ADR-151); a test registers its own provider after this.
    /// </remarks>
    public static IServiceCollection AddCustomerAssistant(this IServiceCollection services)
    {
        services
            .AddOptions<AssistantOptions>()
            .BindConfiguration(AssistantOptions.SectionName);

        services.AddCustomerTools<CustomerReadTools>();
        services.AddSingleton<TurnCredential>();
        services.AddSingleton<IAssistantProvider>(sp =>
        {
            AssistantOptions options = sp.GetRequiredService<IOptions<AssistantOptions>>().Value;

            return options.ProviderInEffect(sp.GetRequiredService<IHostEnvironment>()) == AssistantOptions.Scripted
                ? new ScriptedReplyProvider()
                : AnthropicProviderFactory.Create(options, sp.GetRequiredService<TimeProvider>());
        });
        services.AddSingleton<AssistantRuntime>();
        services.AddSingleton<PhotoScans>();
        services.AddSingleton<FrameReader>();

        services.AddRateLimiter(limiter =>
        {
            // Neither policy limits a subject that is not a GUID: it holds no conversation and can start none (§11.4).
            limiter.AddPolicy(
                AssistantEndpoints.StartPolicy,
                context => context.RequestServices.GetRequiredService<ICurrentUser>().TryGetId(out Guid customer)
                    ? RateLimitPartition.GetFixedWindowLimiter(
                        customer,
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = context.RequestServices
                                .GetRequiredService<IOptions<AssistantOptions>>()
                                .Value
                                .TurnsPerMinute,
                            Window = TimeSpan.FromMinutes(1),
                            QueueLimit = 0
                        })
                    : RateLimitPartition.GetNoLimiter(Guid.Empty));

            // A window of its own, so a scan's frames leave the customer's conversations their starts (ADR-369).
            limiter.AddPolicy(
                PhotoScanEndpoints.FramePolicy,
                context => context.RequestServices.GetRequiredService<ICurrentUser>().TryGetId(out Guid customer)
                    ? RateLimitPartition.GetFixedWindowLimiter(
                        customer,
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = context.RequestServices
                                .GetRequiredService<IOptions<AssistantOptions>>()
                                .Value
                                .FramesPerMinute,
                            Window = TimeSpan.FromMinutes(1),
                            QueueLimit = 0
                        })
                    : RateLimitPartition.GetNoLimiter(Guid.Empty));

            // Held for the stream's life, which no start limit bounds: each reconnect is a new request (ADR-204).
            limiter.AddPolicy(
                AssistantEndpoints.StreamPolicy,
                context => context.RequestServices.GetRequiredService<ICurrentUser>().TryGetId(out Guid customer)
                    ? RateLimitPartition.GetConcurrencyLimiter(
                        customer,
                        _ => new ConcurrencyLimiterOptions
                        {
                            PermitLimit = context.RequestServices
                                .GetRequiredService<IOptions<AssistantOptions>>()
                                .Value
                                .StreamsPerCustomer,
                            QueueLimit = 0
                        })
                    : RateLimitPartition.GetNoLimiter(Guid.Empty));

            // §10.3's write, with the code that tells a client this host refused rather than the gateway (§10.5).
            // No Retry-After: its one form is the gateway's RetryAfterHeader, which this host cannot reference.
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            limiter.OnRejected = async (context, _) =>
            {
                context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                bool stream = context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()
                    ?.PolicyName == AssistantEndpoints.StreamPolicy;

                // Try, so a caller that accepts no problem body still gets the 429 (§10.3).
                await context.HttpContext.RequestServices
                    .GetRequiredService<IProblemDetailsService>()
                    .TryWriteAsync(new ProblemDetailsContext
                    {
                        HttpContext = context.HttpContext,
                        ProblemDetails =
                        {
                            Status = StatusCodes.Status429TooManyRequests,
                            Title = "Too many requests",
                            Detail = stream
                                ? "This customer holds as many assistant event streams open as this host allows."
                                : "This customer has started as much assistant work as a minute allows.",
                            Extensions = { ["code"] = AssistantEndpoints.RateLimitedCode }
                        }
                    });
            };
        });

        return services;
    }

    /// <summary>One more source of the assistant's tools.</summary>
    public static IServiceCollection AddCustomerTools<TSource>(this IServiceCollection services)
        where TSource : CustomerToolSource =>
        services
            .AddSingleton<TSource>()
            .AddSingleton<CustomerToolSource>(sp => sp.GetRequiredService<TSource>());
}
