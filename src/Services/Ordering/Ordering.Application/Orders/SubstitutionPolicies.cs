using System.Collections.Frozen;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders;

/// <summary>The wire vocabulary for <see cref="SubstitutionPolicy"/>, in a placement and the packing read.</summary>
public static class SubstitutionPolicies
{
    public const string Allow = "allow";

    public const string Ask = "ask";

    public const string Refuse = "refuse";

    private static readonly FrozenDictionary<string, SubstitutionPolicy> ByCode =
        new Dictionary<string, SubstitutionPolicy>(StringComparer.Ordinal)
        {
            [Allow] = SubstitutionPolicy.Allow,
            [Ask] = SubstitutionPolicy.Ask,
            [Refuse] = SubstitutionPolicy.Refuse
        }.ToFrozenDictionary();

    private static readonly FrozenDictionary<SubstitutionPolicy, string> ToCodeMap =
        ByCode.ToFrozenDictionary(p => p.Value, p => p.Key);

    /// <summary>A customer who said nothing is asked; an unknown code is refused, never defaulted (ADR-334).</summary>
    public static bool TryParse(string? code, out SubstitutionPolicy policy) =>
        ByCode.TryGetValue(code ?? Ask, out policy);

    public static string ToCode(SubstitutionPolicy policy) => ToCodeMap[policy];
}
