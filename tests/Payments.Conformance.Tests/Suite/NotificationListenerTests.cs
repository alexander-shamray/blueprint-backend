using System.Globalization;
using System.Net;
using System.Text;
using PspSimulator;
using Shouldly;
using Xunit;

namespace Payments.Conformance.Tests.Suite;

/// <summary>The listener's fault meets the payment it is armed for and no other, whenever its report comes.</summary>
public sealed class NotificationListenerTests
{
    private const string Channel = "under-test";
    private static readonly string Secret = Guid.NewGuid().ToString("N");

    [Fact]
    public async Task A_delivery_that_comes_before_its_payment_has_a_reference_is_held_and_then_meets_the_fault()
    {
        await using NotificationListener listener = await NotificationListener.StartAsync(Loopback, Channel, Secret);
        using HttpClient client = new() { BaseAddress = listener.Address };

        listener.Await(Fault.Refuse);
        Task<HttpResponseMessage> early = DeliverAsync(client, "psp_early");
        Task<HttpResponseMessage> other = DeliverAsync(client, "psp_other");
        await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);
        early.IsCompleted.ShouldBeFalse("held until the payment the fault is for has its reference");
        other.IsCompleted.ShouldBeFalse();

        listener.Arm(Fault.Refuse, "psp_early");

        (await early).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await other).StatusCode.ShouldBe(HttpStatusCode.NoContent, "another payment's report is taken as ever");
        (await DeliverAsync(client, "psp_early")).StatusCode.ShouldBe(HttpStatusCode.NoContent, "the fault is spent");
    }

    [Fact]
    public async Task A_check_that_fails_before_its_payment_has_a_reference_lets_what_was_held_through()
    {
        await using NotificationListener listener = await NotificationListener.StartAsync(Loopback, Channel, Secret);
        using HttpClient client = new() { BaseAddress = listener.Address };

        listener.Await(Fault.Drop);
        Task<HttpResponseMessage> held = DeliverAsync(client, "psp_held");
        await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);
        held.IsCompleted.ShouldBeFalse("held, so the disarming is what lets it through");
        listener.Disarm();

        (await held).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    private static string Loopback => "http://127.0.0.1:0";

    private static Task<HttpResponseMessage> DeliverAsync(HttpClient client, string reference)
    {
        byte[] body = Encoding.UTF8.GetBytes($"{{ \"reference\": \"{reference}\", \"kind\": \"authorised\" }}");
        string stamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        HttpRequestMessage request = new(HttpMethod.Post, $"v1/payments/notifications/{Channel}")
        {
            Content = new ByteArrayContent(body)
        };
        request.Headers.Add(NotificationSigner.TimestampHeader, stamp);
        request.Headers.Add(NotificationSigner.SignatureHeader, NotificationSigner.Sign(Secret, stamp, body));

        return client.SendAsync(request, TestContext.Current.CancellationToken);
    }
}
