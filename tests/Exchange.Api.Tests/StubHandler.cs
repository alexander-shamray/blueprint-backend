using System.Net;
using System.Text;

namespace Exchange.Api.Tests;

/// <summary>Answers each request from a function, and keeps what was asked.</summary>
internal sealed class StubHandler(Func<HttpRequestMessage, (HttpStatusCode Status, string Body)> answer)
    : HttpMessageHandler
{
    public List<(string Method, string Target, string? Body)> Asked { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        string? body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
        Asked.Add((request.Method.Method, request.RequestUri!.PathAndQuery, body));
        (HttpStatusCode status, string answered) = answer(request);

        return new HttpResponseMessage(status)
        {
            Content = new StringContent(answered, Encoding.UTF8, "application/json"),
            RequestMessage = request
        };
    }

    public HttpClient Client(string address = "http://peer.invalid/") => new(this) { BaseAddress = new Uri(address) };
}
