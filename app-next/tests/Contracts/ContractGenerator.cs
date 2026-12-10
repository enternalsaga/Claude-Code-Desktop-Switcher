using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Switcher.Tests.Contracts;

/// <summary>Writes ui\src\generated\contracts.ts: the records as the bridge serializes them, plus the Methods and Events maps.</summary>
public sealed class ContractGenerator
{
    private static readonly HashSet<Type> Numbers = [typeof(int), typeof(long), typeof(short), typeof(byte), typeof(uint), typeof(double), typeof(float), typeof(decimal)];
    private static readonly string[] Texts = [nameof(String), nameof(DateTime), nameof(Guid)];

    private readonly NullabilityInfoContext nullability = new();
    private readonly SortedDictionary<string, (Type Type, string Body)> interfaces = new(StringComparer.Ordinal);

    public static string Render(Assembly assembly) => Render(assembly.GetTypes());

    public static string Render(IEnumerable<Type> types) => new ContractGenerator().Write([.. types]);

    private string Write(Type[] types)
    {
        var methods = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var events = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var type in types)
        {
            if (type.GetCustomAttribute<BridgeAttribute>() is { } bridge) methods.Add(bridge.Method, MethodShape(type));
            if (type.GetCustomAttribute<BridgeEventAttribute>() is { } pushed) events.Add(pushed.Name, TsType(type));
        }

        var ts = new StringBuilder("// Generated from the C# records by app-next/tests/Contracts. Do not edit: see ContractTypesTests.cs.\n");
        foreach (var (name, (_, body)) in interfaces) ts.Append($"\nexport interface {name} {{\n{body}}}\n");
        Map(ts, "Methods", methods);
        Map(ts, "Events", events);
        return ts.ToString();
    }

    private static void Map(StringBuilder ts, string name, SortedDictionary<string, string> entries)
    {
        ts.Append($"\nexport interface {name} {{\n");
        foreach (var (key, value) in entries) ts.Append($"  '{key}': {value};\n");
        ts.Append("}\n");
    }

    private string MethodShape(Type request)
    {
        var shape = request.GetInterfaces().Single(i => i.IsGenericType && (i.GetGenericTypeDefinition() == typeof(IRequest<>) || i.GetGenericTypeDefinition() == typeof(IJobRequest<>)));
        var parameters = BridgeJson.Options.GetTypeInfo(request).Properties.Count == 0 ? "undefined" : TsType(request, isRequest: true);
        var result = TsType(shape.GetGenericArguments()[0]);
        return shape.GetGenericTypeDefinition() == typeof(IRequest<>)
            ? $"{{ params: {parameters}; result: {result} }}"
            : $"{{ params: {parameters}; result: {TsType(typeof(JobStarted))}; job: {result} }}";
    }

    private string TsType(Type type, NullabilityInfo? info = null, bool isRequest = false)
    {
        if (Nullable.GetUnderlyingType(type) is { } value) return TsType(value) + " | null";
        if (type == typeof(object) || type == typeof(JsonElement)) return "unknown";
        var ts = NotNull(type, info, isRequest);
        return !type.IsValueType && info?.ReadState == NullabilityState.Nullable ? ts + " | null" : ts;
    }

    private string NotNull(Type type, NullabilityInfo? info, bool isRequest)
    {
        if (type == typeof(bool)) return "boolean";
        if (type.IsEnum) return string.Join(" | ", Enum.GetNames(type).Select(n => $"'{JsonNamingPolicy.CamelCase.ConvertName(n)}'"));
        if (Numbers.Contains(type)) return "number";
        if (type.Namespace == nameof(System) && Texts.Contains(type.Name)) return "string";

        var json = BridgeJson.Options.GetTypeInfo(type);
        var element = info?.ElementType ?? info?.GenericTypeArguments.LastOrDefault();
        switch (json.Kind)
        {
            case JsonTypeInfoKind.Dictionary when json.KeyType == typeof(string):
                return $"Record<string, {TsType(json.ElementType!, element)}>";
            case JsonTypeInfoKind.Enumerable:
                var item = TsType(json.ElementType!, element);
                return item.Contains('|') ? $"({item})[]" : $"{item}[]";
            case JsonTypeInfoKind.Object when !type.IsGenericType && type.Namespace?.StartsWith("Switcher", StringComparison.Ordinal) == true:
                Declare(json, isRequest);
                return type.Name;
            default:
                throw new NotSupportedException($"{type} has no TypeScript form");
        }
    }

    private void Declare(JsonTypeInfo json, bool isRequest)
    {
        var type = json.Type;
        if (interfaces.TryGetValue(type.Name, out var known))
        {
            if (known.Type != type) throw new NotSupportedException($"two records are called {type.Name}: {known.Type} and {type}");
            return;
        }
        // reserved before the properties, so a record that holds itself ends
        interfaces[type.Name] = (type, "");
        // a request may leave out what the record gives a default
        var optional = isRequest
            ? type.GetConstructors().SelectMany(c => c.GetParameters()).Where(p => p.HasDefaultValue).Select(p => p.Name!).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : [];
        var body = new StringBuilder();
        foreach (var property in json.Properties)
        {
            var info = property.AttributeProvider is PropertyInfo p ? nullability.Create(p) : null;
            var mark = optional.Contains(property.Name) ? "?" : "";
            body.Append($"  {property.Name}{mark}: {TsType(property.PropertyType, info)};\n");
        }
        interfaces[type.Name] = (type, body.ToString());
    }
}
