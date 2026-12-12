using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Switcher.Core;

/// <summary>Every look at the machine the quarantine takes, so that tests give temp roots, fake volumes and a fake clock.</summary>
/// <param name="RootFor">The quarantine root of the volume a path is on.</param>
/// <param name="Roots">Every root to list and purge.</param>
/// <param name="VolumeSerial">Of the volume holding an existing path; null when it cannot be read.</param>
/// <param name="CloudRoots">OneDrive and CFAPI sync roots.</param>
/// <param name="Log">Ids and paths only, never chat content.</param>
public sealed record QuarantineProbes(Func<string, string> RootFor, Func<IReadOnlyList<string>> Roots, Func<string, ulong?> VolumeSerial,
    Func<IReadOnlyList<string>> CloudRoots, Func<DateTimeOffset> Clock, Action<string> Log);

/// <summary>One entry of the quarantine: its manifest and where it lies. <paramref name="Item"/> is &lt;root&gt;\&lt;runId&gt;\&lt;n&gt;.</summary>
public sealed record QuarantineEntry(string Root, string RunDir, string Number, string ManifestPath, string Item, JsonObject Manifest)
{
    public string Source => Text("source");
    public string Group => Text("group");
    public string Label => Text("label");
    public string OriginalPath => Text("originalPath");
    public long Bytes => Manifest["bytes"] is JsonValue v && v.TryGetValue(out long bytes) ? bytes : 0;
    public bool Partial => Manifest["purgePartial"] is JsonValue v && v.TryGetValue(out bool partial) && partial;

    /// <summary>Null when the manifest does not say a date this app can read: such an item is never purged by age.</summary>
    public DateTimeOffset? PurgeAfter => Date(Manifest["purgeAfter"]);

    private string Text(string name) => Manifest[name] is JsonValue v && v.TryGetValue(out string? text) ? text ?? "" : "";

    // seconds since 1970 as this app and DiskAtlas write it, or ISO 8601 as this app wrote it first
    private static DateTimeOffset? Date(JsonNode? node)
    {
        if (node is not JsonValue value) return null;
        if (value.TryGetValue(out string? text))
            return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;
        return value.TryGetValue(out double seconds) && seconds is > 0 and < 1e11 ? DateTimeOffset.FromUnixTimeSeconds((long)seconds) : null;
    }
}

/// <summary>
/// UI-48: chats whose paths are too long for the Recycle Bin are renamed, whole and on the same volume, into
/// &lt;Drive&gt;:\$DiskAtlasQuarantine\&lt;runId&gt;\&lt;n&gt;\ with &lt;n&gt;.json beside it, and deleted for good after
/// <see cref="Retention"/>. The root and the manifest are shared with DiskAtlas (its D51).
/// </summary>
public sealed partial class QuarantineStore(QuarantineProbes probes)
{
    public const string FolderName = "$DiskAtlasQuarantine";
    public const string OurSource = "sessionjanus";
    public static readonly TimeSpan Retention = TimeSpan.FromDays(14);

    /// <summary>A claim of a purge or restore that died is taken over after this long.</summary>
    private static readonly TimeSpan StaleClaim = TimeSpan.FromHours(1);

    // moves, restores and "Purge now" one at a time; the timed purge has its own, so that a long one holds up no Delete
    private readonly Lock gate = new(), aged = new();

    /// <summary>Every entry with a readable manifest under every root; a root or run folder that is a link is left alone.</summary>
    public IReadOnlyList<QuarantineEntry> Entries()
    {
        var entries = new List<QuarantineEntry>();
        foreach (var root in probes.Roots().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var top = Path.GetFullPath(root).TrimEnd('\\');
            foreach (var run in Children(top))
            {
                if (!run.Attributes.HasFlag(FileAttributes.Directory)) continue;
                if (IsLink(run.Attributes))
                {
                    probes.Log($"quarantine: {Path.Combine(top, run.Name)} is a junction or link and is left alone");
                    continue;
                }
                var runDir = Path.Combine(top, run.Name);
                foreach (var file in Children(runDir))
                {
                    var number = Path.GetFileNameWithoutExtension(file.Name);
                    // only <n>.json: a temp manifest or a stray file is not an entry
                    if (!file.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || number.Length == 0 || !number.All(char.IsAsciiDigit)) continue;
                    var path = Path.Combine(runDir, file.Name);
                    if (Read(path, top) is { } manifest) entries.Add(new(top, runDir, number, path, Path.Combine(runDir, number), manifest));
                }
            }
        }
        return entries;
    }

    private IEnumerable<FileSystemInfo> Children(string folder)
    {
        try
        {
            var info = new DirectoryInfo(Extended(folder));
            if (!info.Exists || IsLink(info.Attributes)) return [];
            return info.GetFileSystemInfos();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            probes.Log($"quarantine: {folder} could not be read: {ex.Message}");
            return [];
        }
    }

    // DiskAtlas's D51 rules for what is an item: schema 1, a purge date, and an original path outside the root
    private JsonObject? Read(string manifest, string root)
    {
        try
        {
            // shares delete, so that reading never keeps a purge or a restore from removing the manifest
            using var reader = new StreamReader(new FileStream(Extended(manifest), FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete));
            var node = JsonNode.Parse(reader.ReadToEnd()) as JsonObject;
            if (node is not null && node["schema"] is JsonValue value && value.TryGetValue(out int version) && version == 1 &&
                node["purgeAfter"] is not null && !LiesInside(node["originalPath"], root)) return node;
            // anything else, a newer format included, is left exactly as it is
            probes.Log($"quarantine: the manifest {manifest} is not valid and is left alone");
            return null;
        }
        // gone since the folder was listed: DiskAtlas purges the same root
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            probes.Log($"quarantine: the manifest {manifest} could not be read: {ex.Message}");
            return null;
        }
    }

    private static bool LiesInside(JsonNode? original, string root)
    {
        if (original is not JsonValue value || !value.TryGetValue(out string? path) || !Path.IsPathFullyQualified(path)) return false;
        try { return Within(Path.GetFullPath(path), root); }
        // not a path at all: nothing can be restored to it, and it says nothing about the quarantine
        catch (ArgumentException) { return false; }
    }

    // temp then rename, so that a manifest is never half written
    private static void Write(string path, JsonObject manifest)
    {
        var temp = path + ".tmp";
        File.WriteAllText(Extended(temp), manifest.ToJsonString());
        File.Move(Extended(temp), Extended(path), overwrite: true);
    }

    // DiskAtlas or an antivirus may read a manifest without sharing delete, and is gone in a moment. No caller is on the
    // UI thread. What is still held after the last try is thrown, and cleared by a later pass
    private void DeleteManifest(string manifest)
    {
        const int tries = 10, sharingViolation = unchecked((int)0x80070020);
        for (var i = 1; ; i++)
        {
            try
            {
                File.Delete(Extended(manifest));
                return;
            }
            catch (Exception ex) when (i < tries && (ex is UnauthorizedAccessException || ex is IOException { HResult: sharingViolation }))
            {
                if (i == 1) probes.Log($"quarantine: {manifest} is in use, trying again");
                Thread.Sleep(20);
            }
        }
    }

    /// <summary>
    /// Claims an item by renaming it (or the stale claim of it) to &lt;n&gt;.&lt;verb&gt;-sessionjanus-&lt;pid&gt;, so that a
    /// restore and a purge, ours or DiskAtlas's, never act on the same one. Null: somebody else holds it.
    /// </summary>
    private string? Claim(string held, string item, string verb)
    {
        var claim = $"{item}.{verb}-{OurSource}-{Environment.ProcessId}";
        if (!held.Equals(claim, StringComparison.OrdinalIgnoreCase) && !RenameExclusive(held, claim)) return null;
        if (!held.Equals(item, StringComparison.OrdinalIgnoreCase)) probes.Log($"quarantine: took over {held} as {claim}");
        // for an app that measures the age of a claim by the folder's time
        try { Directory.SetLastWriteTimeUtc(Extended(claim), probes.Clock().UtcDateTime); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return claim;
    }

    private void Release(string claim, string item)
    {
        if (Rename(claim, item) is not 0 and var error) probes.Log($"quarantine: {claim} could not be given back its name (error {error})");
    }

    /// <summary>Where the folder of an entry is now.</summary>
    private enum Hold
    {
        /// <summary>Under its own name.</summary>
        Here,
        /// <summary>A restore that died held it more than an hour ago.</summary>
        StaleRestore,
        /// <summary>A purge that died held it more than an hour ago: a part of it may be gone.</summary>
        StalePurge,
        /// <summary>Purged, or claimed just now.</summary>
        Elsewhere,
    }

    private (Hold State, string? Path) HeldAt(QuarantineEntry e)
    {
        if (Exists(e.Item)) return (Hold.Here, e.Item);
        var claims = Claims(e);
        var old = claims.FirstOrDefault(d => probes.Clock().UtcDateTime - ClaimedAt(d) > StaleClaim);
        if (old is null) return (Hold.Elsewhere, null);
        var state = old.Name.StartsWith(e.Number + ".purging-", StringComparison.OrdinalIgnoreCase) ? Hold.StalePurge : Hold.StaleRestore;
        return (state, Path.Combine(e.RunDir, old.Name));
    }

    private bool Gone(QuarantineEntry e) => !Exists(e.Item) && Claims(e).Count == 0;

    private List<DirectoryInfo> Claims(QuarantineEntry e) => Children(e.RunDir).OfType<DirectoryInfo>()
        .Where(d => d.Name.StartsWith(e.Number + ".purging-", StringComparison.OrdinalIgnoreCase) ||
                    d.Name.StartsWith(e.Number + ".restoring-", StringComparison.OrdinalIgnoreCase))
        .ToList();

    // NTFS's change time moves when a folder is renamed, so it dates the claim whether or not its holder touched the folder
    private DateTime ClaimedAt(DirectoryInfo claim)
    {
        var written = claim.LastWriteTimeUtc;
        return ChangedUtc(claim.FullName) is { } changed && changed > written ? changed : written;
    }

    // what is acted on must be a folder under its own run
    private string? Refusal(QuarantineEntry e, string? held)
    {
        if (held is null) return null;
        if (!Path.GetFullPath(held).StartsWith(e.RunDir + '\\', StringComparison.OrdinalIgnoreCase)) return "its folder is outside its run folder";
        try { return IsLink(File.GetAttributes(Extended(held))) ? "its folder is a junction or link that leads outside its run folder" : null; }
        // taken since it was found: the claim that follows fails
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "its folder could not be looked at"; }
    }
}
