using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Switcher.Core;

/// <summary>A file to put in a bundle: from <paramref name="SourcePath"/>, or the text <paramref name="Content"/>.</summary>
public sealed record BundleInput(string Role, string Path, string? SourcePath = null, string? Content = null);

public sealed record BundleFile(string Role, string Path, long Size, string Sha256);

public sealed record BundleLineage(string? PreviousBundleId, string ContentSha256);

public sealed record BundleRedaction(bool Scanned, int Findings, bool TranscriptRedacted);

/// <summary>manifest.json. Source keeps whatever keys the writing harness put there.</summary>
public sealed record BundleManifest(string Format, int Version, string BundleId, string ChatKey, JsonObject Source,
    IReadOnlyList<BundleFile> Files, BundleLineage Lineage, BundleRedaction? Redaction, JsonNode? Encryption);

/// <summary>Limits for a bundle that may come from another machine. The ratio is only judged above RatioFloor.</summary>
public sealed record BundleLimits(long MaxTotalBytes = 1L << 30, int MaxEntries = 20000, long MaxManifestBytes = 1 << 20,
    long MaxRatio = 200, long RatioFloor = 1 << 20);

/// <summary>A bundle that is refused; the message is the one the PowerShell app shows.</summary>
public sealed class BundleException(string message) : IOException(message);

/// <summary>Bundle v1 (New-HarnessBundle, Read-HarnessBundle): a zip with a manifest that lists every file and its sha256.</summary>
public static class HarnessBundle
{
    private const string ManifestName = "manifest.json";
    private static readonly UTF8Encoding Utf8 = new(false);

    /// <summary>A relative, forward-slash path with no empty, '.' or '..' segment.</summary>
    public static bool IsSafeEntryName(string? name) =>
        !string.IsNullOrEmpty(name) && !name.Contains('\\') && !name.Contains(':') && !name.StartsWith('/') &&
        name.Split('/').All(s => s is not ("" or "." or ".."));

    /// <summary>
    /// Writes beside the target and moves into place last, so a failure never leaves a half-written bundle. The manifest is
    /// never encrypted, so the title and the working folder in it are redacted.
    /// </summary>
    public static BundleManifest Create(string outPath, JsonObject source, IReadOnlyList<BundleInput> files,
        BundleRedaction? redaction = null, string? previousBundleId = null, long maxBytes = 512L << 20)
    {
        // the cap is checked on sizes alone, before any file is read or written
        var total = files.Sum(f => f.Content is not null ? Utf8.GetByteCount(f.Content) : new FileInfo(f.SourcePath!).Length);
        if (total > maxBytes) throw new BundleException($"bundle-too-large: {total} bytes is over the {maxBytes} byte limit");
        var entries = new List<(BundleInput Input, byte[] Bytes)>();
        foreach (var f in files)
        {
            if (!IsSafeEntryName(f.Path)) throw new BundleException($"Unsafe bundle entry name: {f.Path}");
            entries.Add((f, f.Content is not null ? Utf8.GetBytes(f.Content) : File.ReadAllBytes(f.SourcePath!)));
        }
        var rows = entries.Select(e => new BundleFile(e.Input.Role, e.Input.Path, e.Bytes.Length, Sha256(e.Bytes))).ToList();
        var lines = rows.Order(Comparer<BundleFile>.Create((a, b) => ComparePaths(a.Path, b.Path))).Select(r => $"{r.Path}:{r.Sha256}");
        var manifest = new BundleManifest("harness-bundle", 1, Guid.NewGuid().ToString(), $"{Text(source["harness"])}:{Text(source["chatId"])}",
            Redacted(source), rows, new BundleLineage(previousBundleId, Sha256(Utf8.GetBytes(string.Join('\n', lines)))),
            redaction ?? new BundleRedaction(false, 0, false), null);

        if (Path.GetDirectoryName(outPath) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
        if (Directory.Exists(outPath)) throw new BundleException($"OutPath is a folder: {outPath}");
        var tmp = outPath + ".tmp";
        try
        {
            using (var zip = new ZipArchive(File.Create(tmp), ZipArchiveMode.Create))
            {
                Add(zip, ManifestName, JsonSerializer.SerializeToUtf8Bytes(manifest, JsonSerializerOptions.Web));
                foreach (var (input, bytes) in entries) Add(zip, input.Path, bytes);
            }
            File.Move(tmp, outPath, overwrite: true);
        }
        catch
        {
            TryDelete(() => File.Delete(tmp));
            throw;
        }
        return manifest;
    }

    /// <summary>
    /// Checks names, format, version, listing, sizes and sha256 while extracting into <c>extractTo.part</c>, which is renamed
    /// only when every entry is good: a failure leaves nothing behind.
    /// </summary>
    public static BundleManifest Read(string path, string extractTo, BundleLimits? limits = null, CancellationToken ct = default)
    {
        var lim = limits ?? new BundleLimits();
        using var zip = ZipFile.OpenRead(path);
        var target = Path.GetFullPath(extractTo).TrimEnd('\\');
        var part = target + ".part";
        try
        {
            if (zip.Entries.Count > lim.MaxEntries) throw new BundleException($"bundle-limit: more than {lim.MaxEntries} entries");
            var files = zip.Entries.Where(e => !e.FullName.EndsWith('/')).ToList();
            if (files.FirstOrDefault(e => !IsSafeEntryName(e.FullName)) is { } unsafeEntry)
                throw new BundleException($"Unsafe entry in bundle: {unsafeEntry.FullName}");
            var manifest = Manifest(zip, lim);
            // PowerShell's tables ignore case, and so do the file names these entries become
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (zip.Entries.FirstOrDefault(e => !seen.Add(e.FullName)) is { } twice) throw new BundleException($"Duplicate entry in bundle: {twice.FullName}");
            var listed = new HashSet<string>(manifest.Files.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
            if (files.FirstOrDefault(e => e.FullName != ManifestName && !listed.Contains(e.FullName)) is { } extra)
                throw new BundleException($"Entry not listed in manifest: {extra.FullName}");

            if (Directory.Exists(part)) Directory.Delete(part, recursive: true);
            Directory.CreateDirectory(part);
            var total = 0L;
            foreach (var f in manifest.Files)
            {
                ct.ThrowIfCancellationRequested();
                var entry = zip.GetEntry(f.Path) ?? throw new BundleException($"Listed file missing from bundle: {f.Path}");
                var file = Path.GetFullPath(Path.Combine(part, f.Path.Replace('/', '\\')));
                if (!file.StartsWith(part + "\\", StringComparison.OrdinalIgnoreCase)) throw new BundleException($"Entry escapes destination: {f.Path}");
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                (long Size, string Sha256) got;
                using (var output = File.Create(file)) got = Copy(entry, output, Math.Min(f.Size, lim.MaxTotalBytes - total), lim);
                if (got.Size != f.Size) throw new BundleException($"Size mismatch (declared {f.Size}, entry {got.Size}): {f.Path}");
                if (!got.Sha256.Equals(f.Sha256, StringComparison.OrdinalIgnoreCase)) throw new BundleException($"sha256 mismatch: {f.Path}");
                total += got.Size;
            }
            // only an empty folder may be replaced
            if (File.Exists(target) || (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any()))
                throw new BundleException($"Extract target exists: {extractTo}");
            if (Directory.Exists(target)) Directory.Delete(target);
            Directory.Move(part, target);
            return manifest;
        }
        catch
        {
            if (Directory.Exists(part)) TryDelete(() => Directory.Delete(part, recursive: true));
            throw;
        }
    }

    private static BundleManifest Manifest(ZipArchive zip, BundleLimits limits)
    {
        var entry = zip.GetEntry(ManifestName) ?? throw new BundleException("Bundle has no manifest.json");
        using var buffer = new MemoryStream();
        Copy(entry, buffer, limits.MaxManifestBytes, limits);
        BundleManifest? manifest;
        try
        {
            var root = JsonNode.Parse(buffer.ToArray()) as JsonObject;
            // read the two keys that say what this is before the shape is trusted
            var format = Text(root?["format"]);
            if (format != "harness-bundle") throw new BundleException($"Unknown bundle format: {format}");
            var version = Text(root!["version"]);
            if (version != "1") throw new BundleException($"Unsupported bundle version: {version}");
            manifest = root.Deserialize<BundleManifest>(JsonSerializerOptions.Web);
        }
        catch (JsonException ex) { throw new BundleException($"Bad manifest.json: {ex.Message}"); }
        if (manifest!.Files is null || manifest.Files.Any(f => f is null || f.Path is null)) throw new BundleException("Bad manifest.json: no file list");
        return manifest with { Source = manifest.Source ?? [] };
    }

    // counts the bytes actually produced, never the sizes in the zip header
    private static (long Size, string Sha256) Copy(ZipArchiveEntry entry, Stream output, long maxBytes, BundleLimits limits)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var input = entry.Open();
        var buffer = new byte[81920];
        var size = 0L;
        int read;
        while ((read = input.Read(buffer)) > 0)
        {
            size += read;
            if (size > maxBytes) throw new BundleException($"bundle-limit: {entry.FullName} is larger than allowed ({maxBytes} bytes)");
            if (size > limits.RatioFloor && size > limits.MaxRatio * Math.Max(entry.CompressedLength, 1))
                throw new BundleException($"bundle-limit: {entry.FullName} compresses suspiciously well");
            hash.AppendData(buffer, 0, read);
            output.Write(buffer, 0, read);
        }
        return (size, Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    private static JsonObject Redacted(JsonObject source)
    {
        var copy = (JsonObject)source.DeepClone();
        if (Text(copy["title"]) is { Length: > 0 } title) copy["title"] = SecretScan.Protect(title);
        if (copy["cwd"] is JsonObject cwd)
            foreach (var key in (string[])["absolute", "relative"])
                if (Text(cwd[key]) is { Length: > 0 } value) cwd[key] = SecretScan.Protect(value);
        return copy;
    }

    private static string? Text(JsonNode? node) => node?.ToString();

    private static void Add(ZipArchive zip, string name, byte[] bytes)
    {
        using var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        stream.Write(bytes);
    }

    private static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static void TryDelete(Action delete)
    {
        try { delete(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // contentSha256 must match the PowerShell app's, whose Sort-Object uses the Windows (NLS) ordering; .NET's own is ICU's
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int CompareStringEx(string locale, uint flags, string a, int aLength, string b, int bLength,
        IntPtr version, IntPtr reserved, IntPtr param);

    private static int ComparePaths(string a, string b) =>
        CompareStringEx("", 1 /* NORM_IGNORECASE */, a, a.Length, b, b.Length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) - 2;
}
