using Common.Application;
using Exchange.Application.Neighbours;
using Exchange.Domain.Sales;

namespace Exchange.Application.Sales.WriteDocuments;

/// <summary>Writes a packed order's documents.</summary>
/// <param name="Counted">The locations another system counts, as Inventory says now.</param>
public sealed record WriteDocumentsCommand(OrderId Order, IReadOnlyList<ExternalLocation> Counted) : ICommand<Result>;
