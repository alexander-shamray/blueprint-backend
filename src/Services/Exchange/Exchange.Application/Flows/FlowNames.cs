using Exchange.Domain.Flows;

namespace Exchange.Application.Flows;

/// <summary>What a flow's kind is called on this service's routes.</summary>
public static class FlowNames
{
    public static readonly IReadOnlyList<string> All = [.. Enum.GetValues<FlowKind>().Select(Of)];

    public static bool IsName(string value) => All.Contains(value, StringComparer.Ordinal);

    public static string Of(FlowKind kind) => kind switch
    {
        FlowKind.Products => "products",
        FlowKind.Prices => "prices",
        FlowKind.Stock => "stock",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "No flow is called that.")
    };
}
