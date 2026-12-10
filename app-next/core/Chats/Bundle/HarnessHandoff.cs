using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Switcher.Core;

/// <summary>What the user pastes into the other app, and the transcript file it names.</summary>
public sealed record HandoffFile(string Path, string Prompt, BundleManifest Manifest);

/// <summary>The part of a handoff that is the same for every target (Start-HarnessHandoff).</summary>
public static class HarnessHandoff
{
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Writes the bundle's transcript to the handoff folder, logs the handoff and makes the opening prompt.</summary>
    public static HandoffFile Write(string bundlePath, string handoffFolder, string target, string titleSuffix = "")
    {
        var work = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"handoff-{Guid.NewGuid():N}");
        try
        {
            var manifest = HarnessBundle.Read(bundlePath, work);
            // the id comes from inside the bundle and names a file: only a GUID may do that
            if (!Guid.TryParseExact(manifest.BundleId, "D", out _)) throw new BundleException("bundle-invalid: the bundle id is not a GUID");
            Directory.CreateDirectory(handoffFolder);
            var markdown = System.IO.Path.Combine(handoffFolder, manifest.BundleId + ".md");
            File.Copy(System.IO.Path.Combine(work, "transcript.md"), markdown, overwrite: true);
            var harness = manifest.Source["harness"]?.ToString() ?? "";
            var entry = new JsonObject
            {
                ["bundleId"] = manifest.BundleId, ["source"] = harness, ["target"] = target, ["at"] = DateTime.UtcNow.ToString("o"),
            };
            File.AppendAllText(System.IO.Path.Combine(handoffFolder, "handoff-log.jsonl"), entry.ToJsonString(Compact) + "\n", new UTF8Encoding(false));
            var prompt = $"Continue the work from the {harness} session \"{manifest.Source["title"]}{titleSuffix}\". Read the context in {markdown}, then summarize the current state before continuing.";
            return new(markdown, prompt, manifest);
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
