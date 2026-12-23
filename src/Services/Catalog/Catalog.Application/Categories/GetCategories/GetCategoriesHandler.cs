using System.Data;
using Catalog.Application.Products;
using Common.Application;
using Dapper;

namespace Catalog.Application.Categories.GetCategories;

/// <summary>§6.5's read side over the write table: every node, by the name shown, in the column's collation.</summary>
public sealed class GetCategoriesHandler(IDbConnectionFactory connections)
    : IQueryHandler<GetCategoriesQuery, IReadOnlyList<CategoryDto>>
{
    private const string Sql =
        """
        SELECT
            CategoryId = c.Id,
            Name       = COALESCE(n.Name, c.Name),
            ParentId   = c.ParentId
        FROM catalog.Categories c
        OUTER APPLY
        (
            SELECT TOP (1) l.Name
            FROM catalog.CategoryLocalisations l
            WHERE l.CategoryId = c.Id
                AND l.Locale IN (@Locale, @Language)
            ORDER BY LEN(l.Locale) DESC
        ) n
        ORDER BY COALESCE(n.Name, c.Name), c.Id;
        """;

    public async Task<IReadOnlyList<CategoryDto>> HandleAsync(GetCategoriesQuery query, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        return (await connection.QueryAsync<CategoryDto>(
            new CommandDefinition(
                Sql,
                new { query.Locale, Language = LocalisationRules.LanguageOf(query.Locale) },
                cancellationToken: ct))).AsList();
    }
}
