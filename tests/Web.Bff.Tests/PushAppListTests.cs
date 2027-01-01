// Removed with: Notifications
using Common.TestSupport;
using Microsoft.Extensions.Options;
using Shouldly;
using Web.Bff.Devices;
using Xunit;

namespace Web.Bff.Tests;

/// <summary>§15.4's <c>ValidateOnStart</c> over the apps a device's registration is checked against.</summary>
public class PushAppListTests
{
    /// <summary>ADR-117's app list: a registration cannot be checked against one that names an app
    /// ambiguously.</summary>
    [Theory]
    [InlineData("com.example.shop", "fcm", "com.example.shop", "apns", "2 times")]
    [InlineData("com.example.shop", "fcm", "com.example.shop.ios", "huawei", "not fcm or apns")]
    [InlineData("com.example.shop", "fcm", "com example", "apns", "printable ASCII")]
    public void The_host_refuses_to_start_on_an_app_list_it_cannot_check_against(
        string firstApp,
        string firstPlatform,
        string secondApp,
        string secondPlatform,
        string reason)
    {
        OptionsValidationException refusal = StartRefusal
            .Ask(
                () => new PushAppsFactory((firstApp, firstPlatform), (secondApp, secondPlatform)),
                factory => factory.CreateClient())
            .ShouldBeOfType<OptionsValidationException>();

        refusal.OptionsType.ShouldBe(typeof(PushOptions));
        refusal.Message.ShouldContain(reason);
    }

    [Fact]
    public void The_host_starts_with_no_app_to_push_to()
    {
        // A deployment that sends no push is one, so the refusals above are about the list's shape, not its size.
        using PushAppsFactory factory = new();
        using HttpClient client = factory.CreateClient();

        client.ShouldNotBeNull();
    }

    /// <summary>The fixture's settings with the app list replaced by the one given.</summary>
    private sealed class PushAppsFactory(params (string AppId, string Platform)[] apps) : BffFactory
    {
        protected override IEnumerable<KeyValuePair<string, string?>> Settings =>
        [
            .. base.Settings.Where(setting =>
                !setting.Key.StartsWith(PushOptions.SectionName + ":", StringComparison.Ordinal)),
            .. apps.SelectMany((app, i) => new KeyValuePair<string, string?>[]
            {
                new($"{PushOptions.SectionName}:Apps:{i}:AppId", app.AppId),
                new($"{PushOptions.SectionName}:Apps:{i}:Platform", app.Platform)
            })
        ];
    }
}
