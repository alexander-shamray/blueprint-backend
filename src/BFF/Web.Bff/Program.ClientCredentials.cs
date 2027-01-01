// Removed with the last of: Catalog, Inventory
using Common.Infrastructure.Identity;
using Common.Web;

// The grant this host presents on a hop of its own (§9.7, §11.5, ADR-052); the binding is the host's (§15.4).
public partial class Program
{
    static partial void AddClientCredentials(WebApplicationBuilder builder)
    {
        builder.Services.AddTransient<ClientCredentialsHandler>();
        builder.Services.AddSingleton<ITokenCache, CachingTokenClient>();

        // Validated at start: IOptions<T> always resolves, so ValidateOnBuild cannot see a forgotten binding (§15.4).
        builder.Services
            .AddOptions<ServiceIdentityOptions>()
            .BindConfiguration(ServiceIdentityOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        builder.Services.AddSingleton(new AuthorityKeyName(AuthenticationExtensions.AuthorityKey));

        // The authority §11.3 validates against; its trailing slash keeps a relative discovery path inside the realm.
        builder.Services.AddTokenClient(builder.Configuration[AuthenticationExtensions.AuthorityKey]!);
    }
}
