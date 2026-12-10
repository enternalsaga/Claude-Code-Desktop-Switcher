using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>One line of a machine's index. The JSON is kept as read, so rewriting an index loses nothing.</summary>
public sealed class SyncRow(JsonObject json)
{
    internal const string GuidPattern = "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}";
    private const string PathPattern = @"\Abundles/[a-z][a-z0-9]{0,31}/[A-Za-z0-9_.-]{1,170}/" + GuidPattern + @"\.hbundle\.zip\.enc\z";

    public JsonObject Json { get; } = json;
    public string BundleId => Text("bundleId");
    public string ChatKey => Text("chatKey");
    public string? PreviousBundleId => Json["previousBundleId"]?.ToString();
    public string Harness => Text("harness");
    public string TitleEnc => Text("titleEnc");
    /// <summary>The chat this one hangs under; null for none, and in a line pushed before this was written.</summary>
    public string? ParentChatKey => IsString("parentChatKey") && IsChatKey(Text("parentChatKey")) ? Text("parentChatKey") : null;
    /// <summary>The working folder, encrypted as the title is: a path is as private. "" in an older line.</summary>
    public string ProjectEnc => Text("projectEnc");
    public double LastActivityAt => Number("lastActivityAt") ?? 0;
    public string Path => Text("path");
    public long Size => (long)(Number("size") ?? 0);
    public string Sha256 => Text("sha256");
    public string MachineId => Text("machineId");
    public string PushedAt => Text("pushedAt");

    private string Text(string name) => Json[name]?.ToString() ?? "";

    private double? Number(string name) => Json[name] is JsonValue v && v.GetValueKind() == JsonValueKind.Number &&
        double.TryParse(v.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;

    private bool IsString(string name) => Json[name] is JsonValue v && v.GetValueKind() == JsonValueKind.String;

    // PowerShell matches without case
    private static bool Matches(string text, string pattern) => Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool IsGuid(string text) => Matches(text, @"\A" + GuidPattern + @"\z");

    internal static bool IsChatKey(string text) => Matches(text, @"\A[a-z][a-z0-9]{0,31}:[A-Za-z0-9_.-]{1,128}\z") && !text.Contains("..");

    internal static bool IsBundlePath(string text) => Matches(text, PathPattern) && !text.Contains("..");

    /// <summary>Null for a line that is no valid row of that machine: the file may have been written by anything.</summary>
    internal static SyncRow? Parse(string line, string machineId)
    {
        SyncRow row;
        try
        {
            if (JsonNode.Parse(line) is not JsonObject json) return null;
            _ = json.Count; // a duplicated name only shows when the object is first used
            row = new SyncRow(json);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException) { return null; }
        return IsGuid(row.BundleId) && row.MachineId.Equals(machineId, StringComparison.OrdinalIgnoreCase) && IsChatKey(row.ChatKey) &&
            Matches(row.Harness, @"\A[a-z][a-z0-9]{0,31}\z") && row.ChatKey.Split(':')[0].Equals(row.Harness, StringComparison.OrdinalIgnoreCase) &&
            (row.PreviousBundleId is not { } previous || IsGuid(previous)) && Matches(row.Sha256, @"\A[0-9a-f]{64}\z") &&
            row.Number("lastActivityAt") is not null && row.Number("size") >= 0 && row.IsString("titleEnc") && row.IsString("pushedAt") &&
            IsBundlePath(row.Path) ? row : null;
    }

    /// <summary>
    /// Of this machine's own rows, the ones to delete: everything beyond the newest <paramref name="keep"/> of each chat,
    /// except a bundle that the newest row of another machine was built on.
    /// </summary>
    internal static List<SyncRow> Drops(IEnumerable<SyncRow> own, IEnumerable<SyncRow> others, int keep)
    {
        var same = StringComparer.OrdinalIgnoreCase;
        static IOrderedEnumerable<SyncRow> Newest(IEnumerable<SyncRow> rows) =>
            rows.OrderByDescending(r => r.PushedAt, StringComparer.OrdinalIgnoreCase).ThenByDescending(r => r.LastActivityAt);
        var referenced = others.GroupBy(r => r.ChatKey, same).Select(g => Newest(g).First().PreviousBundleId)
            .Where(id => !string.IsNullOrEmpty(id)).ToHashSet(same);
        return own.GroupBy(r => r.ChatKey, same).SelectMany(g => Newest(g).Skip(keep)).Where(r => !referenced.Contains(r.BundleId)).ToList();
    }
}
