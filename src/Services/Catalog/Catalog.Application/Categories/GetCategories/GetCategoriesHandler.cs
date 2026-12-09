using System.Data;
using Common.Application;
using Dapper;

namespace Catalog.Application.Categories.GetCategories;

/// <summary>§6.5's read side over the write table: every node, by name within the column's collation.</summary>
public sealed class GetCategoriesHandler(IDbConnectionFactory connections)
    : IQueryHandler<GetCategoriesQuery, IReadOnlyList<CategoryDto>>
{
    private const string Sql =
        """
        SELECT
            CategoryId = c.Id,
            Name       = c.Name,
            ParentId   = c.ParentId
        FROM catalog.Categories c
        ORDER BY c.Name, c.Id;
        """;

    public async Task<IReadOnlyList<CategoryDto>> HandleAsync(GetCategoriesQuery query, CancellationToken ct)
    {
        using IDbConnection connection = connections.Create();

        return (await connection.QueryAsync<CategoryDto>(new CommandDefinition(Sql, cancellationToken: ct))).AsList();
    }
}
