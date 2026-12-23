using System.Net.Http.Json;
using System.Text.Json;

namespace Exchange.Infrastructure.Neighbours;

/// <summary>Reads what a peer answered, or throws for the cycle to try again.</summary>
internal static class ServiceAnswers
{
    /// <summary>Strict of what a record requires, since a peer's answer is input like any other (§9.7).</summary>
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    public static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync<T>(Options, ct) ??
            throw new InvalidOperationException($"{response.RequestMessage?.RequestUri?.AbsolutePath} answered null.");
    }
}
