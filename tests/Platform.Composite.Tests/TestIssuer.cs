using System.Security.Cryptography;
using Common.Infrastructure.Identity;
using Common.Web;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Platform.Composite.Tests;

/// <summary>The identity provider stood in for: a key made a run, the tokens it signs, and a host's own JWT
/// scheme told that key in place of a discovery document (§11.3).</summary>
/// <remarks>Everything else about the scheme is the host's: its audience, its lifetime check and ADR-040's
/// bound validate what this signs, on the wire and in process alike (ADR-231).</remarks>
public sealed class TestIssuer : IDisposable
{
    public const string Name = "https://issuer.invalid/realms/commerce";

    private readonly RSA _rsa = RSA.Create(2048);
    private readonly RsaSecurityKey _key;
    private readonly JsonWebTokenHandler _tokens = new();

    public TestIssuer() => _key = new RsaSecurityKey(_rsa) { KeyId = Guid.CreateVersion7().ToString("N") };

    /// <summary>A token for <paramref name="subject"/> as <paramref name="client"/> obtained it, expiring
    /// <paramref name="expiresIn"/> from now; §11.3's lifetime when none is given.</summary>
    public string Token(
        Guid subject,
        string client,
        string[]? permissions = null,
        string audience = AuthenticationExtensions.Audience,
        TimeSpan? expiresIn = null)
    {
        DateTime now = DateTime.UtcNow;
        DateTime expires = now + (expiresIn ?? AuthenticationExtensions.AccessTokenLifetime);

        return _tokens.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Name,
            Audience = audience,
            // Before the expiry whichever side of now that is, so a token made expired is otherwise well formed.
            IssuedAt = expires < now ? expires.AddMinutes(-5) : now,
            NotBefore = expires < now ? expires.AddMinutes(-5) : now,
            Expires = expires,
            SigningCredentials = new SigningCredentials(_key, SecurityAlgorithms.RsaSha256),
            Claims = new Dictionary<string, object>
            {
                ["sub"] = subject.ToString("D"),
                ["azp"] = client,
                [PermissionClaim.Type] = permissions ?? []
            }
        });
    }

    /// <summary>The same as a header's value.</summary>
    public string Bearer(Guid subject, string client, params string[] permissions) =>
        $"Bearer {Token(subject, client, permissions)}";

    /// <summary>Gives the host's JWT scheme this issuer's key and name, so it fetches neither.</summary>
    public void Trust(IServiceCollection services)
    {
        OpenIdConnectConfiguration known = new() { Issuer = Name };
        known.SigningKeys.Add(_key);

        services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, jwt => jwt.Configuration = known);
    }

    public void Dispose() => _rsa.Dispose();
}

/// <summary>§11.5's token source over <see cref="TestIssuer"/>: the token a host's own handler sends, counted,
/// with what that handler evicted.</summary>
public sealed class IssuedTokens(Func<string> issue) : ITokenCache
{
    private int _asked;

    /// <summary>What the next call is handed, which a test replaces to present another token.</summary>
    public Func<string> Issue { get; set; } = issue;

    /// <summary>How many times a token was asked for.</summary>
    public int Asked => _asked;

    /// <summary>Every token evicted, in order.</summary>
    public List<string> Evicted { get; } = [];

    public Task<string> GetAsync(string scope, CancellationToken ct)
    {
        Interlocked.Increment(ref _asked);

        return Task.FromResult(Issue());
    }

    public void Evict(string scope, string token)
    {
        lock (Evicted)
        {
            Evicted.Add(token);
        }
    }
}
