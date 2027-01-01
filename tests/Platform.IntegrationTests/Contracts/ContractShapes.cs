using System.Globalization;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using Shapes = System.Collections.Generic.Dictionary<string, System.Collections.Generic.Dictionary<string, string>>;

namespace Platform.IntegrationTests.Contracts;

/// <summary>Each contract's public members as declarations, and which changes break a consumer (§9.2).</summary>
internal static class ContractShapes
{
    internal const string FileName = "contract-shapes.json";

    /// <summary>Where the record of each service sits: <c>Contracts/&lt;Service&gt;/contract-shapes.json</c>.</summary>
    private const string Folder = "Contracts";

    private const string Required = "required ";

    private static readonly JsonSerializerOptions Written = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // so a generic reads as C#, not as \u003C
        NewLine = "\r\n",
        WriteIndented = true
    };

    /// <summary>One service's live shape, written to the output directory for its record to be replaced from.</summary>
    internal static string Received(string service) =>
        Path.Combine(AppContext.BaseDirectory, $"contract-shapes.{service}.received.json");

    /// <summary>The record's path under the source tree, for a failure to name the file to replace.</summary>
    internal static string RecordPath(string service) =>
        $"tests/Platform.IntegrationTests/{Folder}/{service}/{FileName}";

    internal static Type[] Contracts() => [.. ContractContexts.Assembly.GetTypes().Where(ContractTests.IsContract)];

    internal static Shapes Live() => Of(Contracts());

    /// <summary>One service's live shape, empty where it has no contract.</summary>
    internal static Shapes Live(string service) =>
        Of(Contracts().Where(t => ContractContexts.ServiceOf(t) == service));

    /// <summary>The services with a record, found from the files rather than from a list.</summary>
    internal static string[] RecordedServices()
    {
        DirectoryInfo records = new(Path.Combine(AppContext.BaseDirectory, Folder));

        // The build makes no directory where no service has a record.
        return records.Exists
            ? [.. records
                .GetFiles(FileName, SearchOption.AllDirectories)
                .Select(f => f.Directory!.Name)
                .Order(StringComparer.Ordinal)]
            : [];
    }

    /// <summary>One service's record, empty where it has none.</summary>
    internal static Shapes Recorded(string service)
    {
        string file = Path.Combine(AppContext.BaseDirectory, Folder, service, FileName);

        return File.Exists(file) ? JsonSerializer.Deserialize<Shapes>(File.ReadAllText(file))! : [];
    }

    /// <summary>Every service's record as one, which is what a consumer built against any of them reads.</summary>
    internal static Shapes Recorded() =>
        RecordedServices().SelectMany(s => Recorded(s)).ToDictionary(e => e.Key, e => e.Value);

    internal static Shapes Of(IEnumerable<Type> types)
    {
        NullabilityInfoContext context = new();
        Shapes shapes = [];

        foreach (Type type in types)
        {
            Dictionary<string, string> members = [];

            foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (property.GetIndexParameters().Length > 0)
                    continue;

                string declared = Render(property.PropertyType, context.Create(property));

                members[property.Name] = ContractTests.IsAlwaysSupplied(property, type)
                    ? Required + declared
                    : declared;
            }

            shapes[type.FullName!] = members;
        }

        return shapes;
    }

    /// <summary>What a consumer or a payload built against <paramref name="recorded"/> can fail on.</summary>
    /// <remarks>A rename reads as a member gone; an older payload lacks a new required member (§9.2).</remarks>
    internal static string[] Breaks(Shapes recorded, Shapes live)
    {
        List<string> breaks = [];

        foreach ((string type, Dictionary<string, string> members) in recorded)
        {
            if (!live.TryGetValue(type, out Dictionary<string, string>? current))
            {
                breaks.Add($"{type} is gone");
                continue;
            }

            foreach ((string member, string declared) in members)
            {
                if (!current.TryGetValue(member, out string? now))
                    breaks.Add($"{type}.{member} is gone");
                else if (now != declared)
                    breaks.Add($"{type}.{member} was '{declared}' and is '{now}'");
            }

            breaks.AddRange(
                current
                    .Where(m => !members.ContainsKey(m.Key) && m.Value.StartsWith(Required, StringComparison.Ordinal))
                    .Select(m => $"{type}.{m.Key} is new and required"));
        }

        return [.. breaks];
    }

    /// <summary>Sorted ordinally, so the file is the same text whatever order reflection returns.</summary>
    internal static string Serialise(Shapes shapes)
    {
        SortedDictionary<string, SortedDictionary<string, string>> sorted = new(StringComparer.Ordinal);

        foreach ((string type, Dictionary<string, string> members) in shapes)
            sorted[type] = new SortedDictionary<string, string>(members, StringComparer.Ordinal);

        return JsonSerializer.Serialize(sorted, Written) + "\r\n";
    }

    private static string Render(Type type, NullabilityInfo nullability)
    {
        if (Nullable.GetUnderlyingType(type) is Type underlying)
            return Render(underlying, nullability) + "?";

        string mark = !type.IsValueType && nullability.ReadState == NullabilityState.Nullable ? "?" : "";

        if (type.IsArray)
            return $"{Render(type.GetElementType()!, nullability.ElementType!)}[]{mark}";

        if (!type.IsGenericType)
            return type.FullName + mark;

        Type[] arguments = type.GetGenericArguments();
        List<string> parts = [];
        int taken = 0;

        // Each nested part takes its own arity's arguments, so Outer<T>.Inner and Outer.Inner<T> differ.
        foreach (string part in type.GetGenericTypeDefinition().FullName!.Split('+'))
        {
            string[] split = part.Split('`');
            int arity = split.Length > 1 ? int.Parse(split[1], CultureInfo.InvariantCulture) : 0;

            string[] own =
            [
                .. Enumerable.Range(taken, arity).Select(i => Render(arguments[i], nullability.GenericTypeArguments[i]))
            ];

            taken += arity;
            parts.Add(arity > 0 ? $"{split[0]}<{string.Join(", ", own)}>" : split[0]);
        }

        return string.Join('+', parts) + mark;
    }
}
