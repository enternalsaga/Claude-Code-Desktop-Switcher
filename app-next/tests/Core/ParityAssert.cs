using System.Text.Json;

namespace Switcher.Tests.Core;

/// <summary>
/// Compares a Core result with what the PowerShell functions produced: tests\Golden\&lt;Area&gt;\&lt;name&gt;.json, written by
/// tools\parity\Export-Golden.ps1. Objects need the same keys, arrays the same order, numbers the same value.
/// </summary>
public static class ParityAssert
{
    public static void Golden(string area, string name, object? actual)
    {
        var file = Path.Combine(AppFolder(), "tests", "Golden", area, name + ".json");
        using var expected = JsonDocument.Parse(File.ReadAllText(file));
        using var got = JsonSerializer.SerializeToDocument(actual, JsonSerializerOptions.Web);
        var difference = Compare(expected.RootElement, got.RootElement, "$");
        if (difference is not null) Assert.Fail($"Golden {area}\\{name}: {difference}");
    }

    private static string? Compare(JsonElement expected, JsonElement actual, string at)
    {
        if (expected.ValueKind != actual.ValueKind) return $"{at}: expected {expected.GetRawText()}, got {actual.GetRawText()}";
        switch (expected.ValueKind)
        {
            case JsonValueKind.Object:
                var left = expected.EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
                var right = actual.EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
                if (left.Keys.Except(right.Keys).FirstOrDefault() is { } missing) return $"{at}: '{missing}' is missing";
                if (right.Keys.Except(left.Keys).FirstOrDefault() is { } extra) return $"{at}: '{extra}' is not in the golden file";
                return left.Select(p => Compare(p.Value, right[p.Key], $"{at}.{p.Key}")).FirstOrDefault(d => d is not null);
            case JsonValueKind.Array:
                if (expected.GetArrayLength() != actual.GetArrayLength()) return $"{at}: {expected.GetArrayLength()} items expected, got {actual.GetArrayLength()}";
                return expected.EnumerateArray().Zip(actual.EnumerateArray())
                    .Select((pair, i) => Compare(pair.First, pair.Second, $"{at}[{i}]")).FirstOrDefault(d => d is not null);
            case JsonValueKind.Number:
                return expected.GetDouble() == actual.GetDouble() ? null : $"{at}: expected {expected.GetRawText()}, got {actual.GetRawText()}";
            case JsonValueKind.String:
                return expected.GetString() == actual.GetString() ? null : $"{at}: expected {expected.GetRawText()}, got {actual.GetRawText()}";
            default:
                return null;
        }
    }

    // app-next, found upwards from the build output: the golden files are read where they are committed
    private static string AppFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "app-next.slnx"))) return dir.FullName;
        throw new DirectoryNotFoundException("app-next.slnx was not found above the test output.");
    }
}
