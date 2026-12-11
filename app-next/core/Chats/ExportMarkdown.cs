using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>What the header of an exported chat says. Times are Unix milliseconds.</summary>
public sealed record MarkdownChat(string SessionId, string Title, string Harness, string Profile, string? Cwd, long? Created, double? LastActive);

/// <summary>
/// A chat as a Markdown file: what the user and the assistant said, in order, and each tool call in one line. Outputs and
/// thinking are left out; secrets are replaced, as in every transcript the app writes.
/// </summary>
public static class ExportMarkdown
{
    private const int MaxArg = 200, MaxName = 80;

    public static string Create(MarkdownChat chat, IEnumerable<TranscriptEntry> entries)
    {
        var md = new StringBuilder();
        var created = chat.Created ?? 0;
        var safe = HandoffMarkdown.Protect(entries);
        if (chat.Created is null && safe.Select(e => e.Ts).FirstOrDefault(t => t is not null) is { } stamp &&
            DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var first))
            created = first.ToUnixTimeMilliseconds();
        md.Append("# ").Append(OneLine(chat.Title)).Append("\n\n");
        md.Append("- Harness: ").Append(chat.Harness).Append('\n');
        md.Append("- Profile: ").Append(chat.Profile.Length > 0 ? chat.Profile : "none (command line)").Append('\n');
        if (!string.IsNullOrEmpty(chat.Cwd)) md.Append("- Folder: ").Append(chat.Cwd).Append('\n');
        if (created > 0) md.Append("- Created: ").Append(Time(created)).Append('\n');
        if (chat.LastActive is > 0) md.Append("- Last active: ").Append(Time((long)chat.LastActive.Value)).Append('\n');
        var speaker = "";
        foreach (var e in safe)
        {
            if (e.Tool is { } tool)
            {
                var arg = OneLine(tool.Arg);
                if (arg.Length > MaxArg) arg = arg[..MaxArg] + "...";
                // calls stand together under the turn that made them
                if (speaker != "tool") md.Append('\n');
                md.Append("- tool `").Append(tool.Name).Append('`').Append(arg.Length > 0 ? ": " + arg : "").Append('\n');
                speaker = "tool";
                continue;
            }
            speaker = e.Role.ToLowerInvariant();
            md.Append("\n## ").Append(speaker == "user" ? "User" : "Assistant").Append("\n\n").Append(e.Text.Replace("\r\n", "\n").TrimEnd()).Append('\n');
        }
        return md.ToString();
    }

    /// <summary>&lt;title&gt;-&lt;id8&gt;.md, in characters a file name may hold.</summary>
    public static string FileName(string title, string sessionId)
    {
        var name = OneLine(string.Join(" ", title.Split(Path.GetInvalidFileNameChars())));
        if (name.Length > MaxName) name = name[..MaxName];
        name = name.Trim(' ', '.');
        var id = string.Join("", sessionId.Split(Path.GetInvalidFileNameChars()));
        return $"{(name.Length > 0 ? name : "chat")}-{(id.Length > 8 ? id[..8] : id)}.md";
    }

    /// <summary>Writes a new file; a name that is taken gets a number. Nothing is ever written over.</summary>
    public static string Write(string folder, string fileName, string content)
    {
        var (stem, extension) = (Path.GetFileNameWithoutExtension(fileName), Path.GetExtension(fileName));
        for (var i = 1; ; i++)
        {
            var path = Path.Combine(folder, i == 1 ? fileName : $"{stem} ({i}){extension}");
            FileStream stream;
            try { stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
            catch (IOException) when (File.Exists(path) || Directory.Exists(path)) { continue; }
            using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            writer.Write(content);
            return path;
        }
    }

    private static string OneLine(string text) => Regex.Replace(text, @"\s+", " ").Trim();

    private static string Time(long unixMs) =>
        DateTimeOffset.FromUnixTimeMilliseconds(unixMs).ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}
