// Removed with: Catalog
using Common.Web;
using Web.Bff.ProductImages;

// The image a seller uploads for a product Catalog then publishes, so it goes with Catalog (ADR-458).
public partial class Program
{
    // E.6.11's upload: the store it signs for, and the permission that gates it (§11.4).
    static partial void AddUploads(IServiceCollection services, bool assistantOnly)
    {
        if (!assistantOnly)
            services.AddProductImageUploads();

        services
            .AddAuthorizationBuilder()
            .AddPolicy(BffPermissions.CatalogWrite, p => p.RequirePermission(BffPermissions.CatalogWrite));
    }

    static partial void MapUploads(WebApplication app) =>
        app.MapProductImageEndpoints();   // E.6.11 — signs a URL locally, no hop
}
