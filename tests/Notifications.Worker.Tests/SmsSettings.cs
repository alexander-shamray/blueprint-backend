using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Notifications.Application.Sms;
using Notifications.Infrastructure.Sms;
using SmsRegistration = Notifications.Infrastructure.Sms.DependencyInjection;

namespace Notifications.Worker.Tests;

/// <summary>The SMS channel's registration over the simulator, and a message to send through it.</summary>
internal static class SmsSettings
{
    public const string Key = "not-a-real-sms-key";

    /// <summary>A number the simulator's scripted prefixes leave accepted, under a code nobody is assigned.</summary>
    public const string Number = "+99900000001";

    public const string RefusedNumber = "+99920000001";

    public const string UnavailableNumber = "+99950000001";

    public const string SlowNumber = "+99980000001";

    /// <summary>A number without its plus sign, which a serialised body escapes.</summary>
    public static string Digits(string number) => number[1..];

    public static Dictionary<string, string?> At(string baseUrl) =>
        new()
        {
            [SmsRegistration.BaseUrlKey] = baseUrl,
            [SmsRegistration.ApiKeyKey] = Key
        };

    /// <summary>A first provider at <paramref name="baseUrl"/> and a second to fall back to (ADR-296).</summary>
    public static Dictionary<string, string?> At(string baseUrl, string fallbackUrl) =>
        new(At(baseUrl))
        {
            [SmsRegistration.FallbackBaseUrlKey] = fallbackUrl,
            [SmsRegistration.FallbackApiKeyKey] = Key
        };

    /// <summary>The production registration over an environment, logging to <paramref name="logs"/>.</summary>
    public static ServiceCollection Registered(
        string environment,
        Dictionary<string, string?> settings,
        TimeProvider? clock = null,
        ILoggerProvider? logs = null)
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        ServiceCollection services = new();
        services.AddSingleton(configuration);
        services.AddMetrics();
        services.AddLogging(logging =>
        {
            logging.SetMinimumLevel(LogLevel.Trace);
            if (logs is not null)
                logging.AddProvider(logs);
        });
        services.AddSingleton(clock ?? TimeProvider.System);
        services.AddSmsChannel(configuration, new TestEnvironment { EnvironmentName = environment });

        return services;
    }

    public static OutboundSms To(string number) =>
        new(Guid.CreateVersion7(), number, "Тапсырысыңыз жеткізілді.\nOrder 42.", DateTimeOffset.UtcNow.AddDays(1));
}
