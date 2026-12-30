using System.Net.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RabbitMQ.Client;
using Receipts.Infrastructure.Messaging;
using Shouldly;
using Wolverine;
using Wolverine.RabbitMQ.Internal;
using Xunit;

namespace Receipts.Api.Tests;

/// <summary>ADR-079's broker half, read from the settings Wolverine dials with.</summary>
public sealed class BrokerTlsTests
{
    private static async Task<SslOption> SettingsAsync(string connectionString)
    {
        ServiceCollection services = new();
        services.AddWolverineMessaging(new ConfigurationBuilder()
            .AddInMemoryCollection([new KeyValuePair<string, string?>("ConnectionStrings:RabbitMq", connectionString)])
            .Build());

        // Asynchronously, since Wolverine's options cannot be disposed any other way.
        await using ServiceProvider provider = services.BuildServiceProvider();
        return provider
            .GetRequiredService<WolverineOptions>()
            .Transports.GetOrCreate<RabbitMqTransport>()
            .ConnectionFactory!.Ssl;
    }

    [Theory]
    [InlineData("amqps://guest:guest@receipts-rabbit.invalid")]
    [InlineData("amqps://guest:guest@receipts-rabbit.invalid:5673")]
    public async Task An_amqps_broker_is_dialled_over_tls_and_its_certificate_chain_verified(string connectionString)
    {
        SslOption settings = await SettingsAsync(connectionString);

        settings.Enabled.ShouldBeTrue();
        settings.AcceptablePolicyErrors.ShouldBe(SslPolicyErrors.None);
        settings.CertificateValidationCallback.ShouldBeNull("a callback could accept what the policy refuses");
        settings.ServerName.ShouldBe("receipts-rabbit.invalid", "a blank name accepts any certificate's host");
    }

    [Fact]
    public async Task An_amqp_broker_is_left_as_its_string_says() =>
        (await SettingsAsync("amqp://guest:guest@receipts-rabbit.invalid:5672")).Enabled.ShouldBeFalse();
}
