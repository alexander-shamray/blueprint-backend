using Microsoft.Extensions.DependencyInjection;
using Notifications.Application.Sms;

namespace Notifications.Infrastructure.Sms;

/// <summary>Which provider a text is with: the first, or the second once it fell back (ADR-295).</summary>
internal static class SmsProviders
{
    /// <summary>The provider a send or read of the text goes to; a fault once the second is not named.</summary>
    public static ISmsChannel For(IServiceProvider sp, bool fellBack) =>
        !fellBack
            ? sp.GetRequiredService<ISmsChannel>()
            : sp.GetKeyedService<ISmsChannel>(SmsHop.FallbackClientName) ??
                throw new InvalidOperationException(
                    "A text handed to the second SMS provider was claimed and none is configured.");

    /// <summary>Whether the first's refusal or failure hands the text to a second rather than ending it.</summary>
    public static bool FallsBack(IServiceProvider sp, bool fellBack) =>
        !fellBack &&
        sp.GetService<IServiceProviderIsKeyedService>()?.IsKeyedService(typeof(ISmsChannel), SmsHop.FallbackClientName)
            is true;
}
