using System.Net;
using System.Text.RegularExpressions;
using Xunit;

namespace Keycloak.PhoneSignIn.Tests;

/// <summary>One browser's session against Keycloak's pages: its own cookies, and no redirect followed.</summary>
/// <remarks>
/// Cookies are carried by hand because Keycloak marks its session cookies Secure even on §14.1's plain-HTTP
/// stack, and an HTTP client sends those to no plain-HTTP address, where a browser treats localhost as secure.
/// </remarks>
public sealed partial class Browser(HttpClient http) : IDisposable
{
    private readonly Dictionary<string, string> _cookies = new(StringComparer.Ordinal);

    public async Task<Page> GetAsync(Uri address)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, address);

        return await SendAsync(request);
    }

    public async Task<Page> PostAsync(Uri action, IReadOnlyDictionary<string, string> fields)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, action)
        {
            Content = new FormUrlEncodedContent(fields)
        };

        return await SendAsync(request);
    }

    /// <summary>Forgets the session as a browser does once it has ended, and keeps every other cookie.</summary>
    public void EndSession()
    {
        foreach (string name in _cookies.Keys.Where(IsOfSession).ToList())
            _cookies.Remove(name);
    }

    public void Dispose() => _cookies.Clear();

    private static bool IsOfSession(string cookie) =>
        cookie.StartsWith("KEYCLOAK_", StringComparison.Ordinal) ||
        cookie.StartsWith("AUTH_SESSION", StringComparison.Ordinal) ||
        cookie.StartsWith("KC_", StringComparison.Ordinal);

    private async Task<Page> SendAsync(HttpRequestMessage request)
    {
        if (_cookies.Count > 0)
            request.Headers.Add("Cookie", string.Join("; ", _cookies.Select(c => $"{c.Key}={c.Value}")));

        using HttpResponseMessage response = await http.SendAsync(request, TestContext.Current.CancellationToken);

        if (response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? set))
        {
            foreach (string cookie in set)
            {
                string pair = cookie.Split(';', 2)[0];
                int equals = pair.IndexOf('=', StringComparison.Ordinal);
                _cookies[pair[..equals]] = pair[(equals + 1)..];
            }
        }

        string html = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        return new Page(response.StatusCode, response.Headers.Location, html);
    }

    /// <summary>A page as Keycloak answered it.</summary>
    public sealed partial record Page(HttpStatusCode Status, Uri? Location, string Html)
    {
        /// <summary>Whether the page holds the form of that id.</summary>
        public bool Has(string form) => Forms().ContainsKey(form);

        /// <summary>Where the form of that id posts to.</summary>
        public Uri Action(string form) =>
            Forms().TryGetValue(form, out Uri? action)
                ? action
                : throw new InvalidOperationException(
                    $"The page holds no form '{form}', only {string.Join(", ", Forms().Keys)} ({Status}): {Text()}");

        /// <summary>The page's words without its markup, to say in a failure what Keycloak said.</summary>
        public string Text() => Whitespace().Replace(Tag().Replace(Script().Replace(Html, " "), " "), " ").Trim();

        private Dictionary<string, Uri> Forms()
        {
            Dictionary<string, Uri> forms = new(StringComparer.Ordinal);
            foreach (Match tag in FormTag().Matches(Html))
            {
                Match id = Id().Match(tag.Value);
                Match action = ActionAttribute().Match(tag.Value);
                if (id.Success && action.Success)
                    forms[id.Groups["id"].Value] = new Uri(WebUtility.HtmlDecode(action.Groups["action"].Value));
            }

            return forms;
        }

        [GeneratedRegex("<(script|style)[^>]*>.*?</\\1>", RegexOptions.Singleline)]
        private static partial Regex Script();

        [GeneratedRegex("<[^>]+>")]
        private static partial Regex Tag();

        [GeneratedRegex(@"\s+")]
        private static partial Regex Whitespace();

        [GeneratedRegex("<form[^>]*>")]
        private static partial Regex FormTag();

        [GeneratedRegex("""\sid="(?<id>[^"]+)""")]
        private static partial Regex Id();

        [GeneratedRegex("""\saction="(?<action>[^"]+)""")]
        private static partial Regex ActionAttribute();
    }
}
