namespace Inventory.Application.Stock.GetStock;

public sealed record StockDto(Guid ProductId, decimal Available, decimal Reserved, DateTimeOffset UpdatedAt);
