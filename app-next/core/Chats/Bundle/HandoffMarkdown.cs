using System.Text;
using System.Text.RegularExpressions;

namespace Switcher.Core;

public sealed record TranscriptTool(string Name, string Arg, string Output);

/// <summary>One normalized transcript entry; Role is user, assistant or tool.</summary>
public sealed record TranscriptEntry(string Role, string Text, string? Ts = null, TranscriptTool? Tool = null);

/// <summary>The transcript a chat is handed over with (ConvertTo-HandoffMarkdown). The result is always redacted.</summary>
public static class HandoffMarkdown
{
    private const int MaxOutput = 2048;

    /// <summary>Redacted copies; the input is not changed.</summary>
    public static List<TranscriptEntry> Protect(IEnumerable<TranscriptEntry>? entries) =>
        (entries ?? []).Select(e => new TranscriptEntry(e.Role, SecretScan.Protect(e.Text), e.Ts, e.Tool is null ? null
            : new TranscriptTool(e.Tool.Name, SecretScan.Protect(e.Tool.Arg), SecretScan.Protect(e.Tool.Output)))).ToList();

    /// <summary>
    /// A turn starts at each user entry. The last <paramref name="keepTurns"/> turns are kept in full, earlier ones become one
    /// line: the first sentence of the user's message.
    /// </summary>
    public static string Create(IEnumerable<TranscriptEntry>? entries, string harness, string title, string? cwd = null,
        string? branch = null, IReadOnlyList<string>? artifacts = null, int keepTurns = 40)
    {
        // redacted before any cut: a token cut in half would no longer match its pattern
        var turns = new List<List<TranscriptEntry>>();
        foreach (var e in Protect(entries))
        {
            if (Is(e, "user") || turns.Count == 0) turns.Add([]);
            turns[^1].Add(e);
        }
        var md = new StringBuilder();
        Line(md, $"# Handoff: {title}");
        Line(md, "");
        Line(md, $"- Source harness: {harness}");
        if (!string.IsNullOrEmpty(cwd)) Line(md, $"- Working directory: {cwd}");
        if (!string.IsNullOrEmpty(branch)) Line(md, $"- Git branch: {branch}");
        if (artifacts is { Count: > 0 }) Line(md, $"- Artifacts: {string.Join(", ", artifacts)}");
        Line(md, "");
        var split = Math.Max(0, turns.Count - keepTurns);
        if (split > 0)
        {
            Line(md, $"## Earlier turns (mechanical summary of {split})");
            Line(md, "");
            for (var i = 0; i < split; i++) Line(md, $"{i + 1}. {FirstSentence(turns[i].FirstOrDefault(e => Is(e, "user"))?.Text)}");
            Line(md, "");
        }
        Line(md, $"## Recent turns (last {turns.Count - split})");
        Line(md, "");
        foreach (var e in turns.Skip(split).SelectMany(t => t)) Entry(md, e);
        return SecretScan.Protect(md.ToString().Replace("\r\n", "\n"));
    }

    private static void Entry(StringBuilder md, TranscriptEntry e)
    {
        if (!Is(e, "tool"))
        {
            Line(md, $"### {e.Role}");
            Line(md, e.Text);
            Line(md, "");
            return;
        }
        var arg = Regex.Replace(e.Tool?.Arg ?? "", @"\s+", " ").Trim();
        if (arg.Length > 200) arg = arg[..200] + "...";
        Line(md, $"- tool `{e.Tool?.Name}`: {arg}");
        var output = e.Tool?.Output ?? "";
        if (output.Length == 0) return;
        if (output.Length > MaxOutput) output = output[..MaxOutput] + $"\n... [truncated {output.Length - MaxOutput} more chars]";
        Line(md, "~~~");
        Line(md, output);
        Line(md, "~~~");
    }

    private static string FirstSentence(string? text, int max = 160)
    {
        var line = (text ?? "").Split('\n').Select(l => l.TrimEnd('\r')).FirstOrDefault(l => l.Trim().Length > 0)?.Trim();
        if (line is null) return "";
        var m = Regex.Match(line, @"^(.*?[.!?])(\s|$)");
        if (m.Success) line = m.Groups[1].Value;
        return line.Length > max ? line[..max] + "..." : line;
    }

    private static bool Is(TranscriptEntry e, string role) => e.Role.Equals(role, StringComparison.OrdinalIgnoreCase);

    // CRLF while building, as PowerShell's AppendLine does, so the one replace at the end treats the entries' own text alike
    private static void Line(StringBuilder md, string text) => md.Append(text).Append("\r\n");
}
