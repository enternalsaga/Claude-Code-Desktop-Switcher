using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Switcher.Core;

/// <summary>
/// settings.json, shared with the PowerShell app until cutover (Get-Setting / Set-Setting). Names are matched without case, as
/// PowerShell does. A write goes to a temp file beside it and is swapped in; the previous file stays as .bak. UTF-8 with a BOM.
/// </summary>
public sealed class SettingsStore(string path, Action? waitBeforeRetry = null)
{
    private const int Retries = 3;
    private readonly Action _wait = waitBeforeRetry ?? (() => Thread.Sleep(100)); // replaced by tests
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public string Path { get; } = path;

    /// <summary>The value, or null when the file, the name or readable JSON is missing.</summary>
    public JsonNode? Get(string name)
    {
        try { return Load().FirstOrDefault(p => p.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value?.DeepClone(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public string? GetString(string name) => Get(name) is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// <summary>
    /// Sets one name and keeps the others. A file that is no JSON object is replaced (it stays as .bak). A file that is there but
    /// cannot be opened (PowerShell or a scanner holds it) is never written over: after 3 retries this throws.
    /// </summary>
    public void Set(string name, JsonNode? value)
    {
        var bytes = BytesWith(name, value);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var temp = $"{Path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            if (File.Exists(Path)) File.Replace(temp, Path, Path + ".bak");
            else File.Move(temp, Path);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    /// <summary>The whole file with that one name set, for a caller that writes it through <see cref="SafeWriter"/>.</summary>
    public byte[] BytesWith(string name, JsonNode? value)
    {
        var bag = Load();
        var existing = bag.Select(p => p.Key).FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase));
        bag[existing ?? name] = value?.DeepClone();
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(bag.ToJsonString(Indented))];
    }

    // empty for a missing or damaged file; throws when the file cannot be opened
    private JsonObject Load()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (!File.Exists(Path)) return [];
                // ReadAllText drops the BOM
                if (JsonNode.Parse(File.ReadAllText(Path)) is not JsonObject bag) return [];
                _ = bag.Count; // a duplicated name only shows when the object is first used
                return bag;
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException) { return []; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < Retries) { _wait(); }
        }
    }
}
