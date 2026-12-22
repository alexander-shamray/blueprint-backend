using System.Net;
using System.Text.Json;
using Common.Web;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Ordering.TestSupport;
using Shouldly;
using Xunit;

namespace Ordering.Api.Tests;

/// <summary>§9.7's deadline met by a running SQL command, whose cancellation SqlClient reports as its own fault.
/// </summary>
[Collection(nameof(IntegrationCollection))]
public sealed class RequestDeadlineTests(ServiceFixture fixture) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await fixture.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_query_the_deadline_cancels_is_answered_504_with_the_timed_out_code()
    {
        await using WebApplicationFactory<Program> host = fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
                services.AddCommonRequestTimeouts(TimeSpan.FromSeconds(1))));
        using HttpClient client = host.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, Guid.CreateVersion7().ToString());
        client.DefaultRequestHeaders.Add(TestAuthHandler.PermissionsHeader, OrderingPermissions.List);

        await using SqlConnection holder = new(fixture.ConnectionString);
        await holder.OpenAsync(Ct);
        await using SqlTransaction held = (SqlTransaction)await holder.BeginTransactionAsync(Ct);

        // A schema lock, because row versioning lets a read past any other.
        await using SqlCommand hold = new("ALTER TABLE ordering.OrderSummaries ADD Held int NULL;", holder, held);
        await hold.ExecuteNonQueryAsync(Ct);

        // Several, because the driver reports a cancelled command in more than one way.
        HttpResponseMessage[] answers = await Task.WhenAll(
            Enumerable.Range(0, 8).Select(_ => client.GetAsync("/v1/orders", Ct)));

        answers.Select(answer => answer.StatusCode).ShouldAllBe(status => status == HttpStatusCode.GatewayTimeout);
        foreach (HttpResponseMessage answer in answers)
        {
            using JsonDocument body = JsonDocument.Parse(await answer.Content.ReadAsStringAsync(Ct));
            body.RootElement.GetProperty("code").GetString().ShouldBe(RequestTimeoutExtensions.TimedOutCode);
        }
    }
}
