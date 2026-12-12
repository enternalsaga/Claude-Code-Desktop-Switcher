using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>
/// The working folders of the running Gemini CLIs (node.exe running @google/gemini-cli), and which of its project folders
/// under ~\.gemini\tmp each of them uses. A folder that cannot be read gives '*', which blocks every Gemini chat.
/// </summary>
public static partial class GeminiCli
{
    [GeneratedRegex(@"@google[\\/]gemini-cli[\\/]", RegexOptions.IgnoreCase)]
    private static partial Regex Command();

    [GeneratedRegex(@"\A[0-9a-f]{64}\z", RegexOptions.IgnoreCase)]
    private static partial Regex Hash();

    /// <summary>A failure to list the processes is thrown: then nothing is known.</summary>
    public static List<string> Find(IProcessSource processes, Func<int, string>? readFolder = null)
    {
        var found = new List<string>();
        foreach (var p in processes.Find("node.exe").Where(p => Command().IsMatch(p.CommandLine ?? "")))
        {
            string folder;
            try { folder = (readFolder ?? ClaudeCliFolders.Read)(p.Id).TrimEnd('\\'); }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException or IOException) { folder = "*"; }
            if (folder.Length == 0) folder = "*";
            if (!found.Contains(folder, StringComparer.OrdinalIgnoreCase)) found.Add(folder);
        }
        return found;
    }

    /// <summary>The hash gemini-cli names a project by: SHA-256 of the folder string as it is, not normalised.</summary>
    public static string ProjectHash(string folder) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(folder)));

    /// <summary>
    /// Why a chat of the project folder <paramref name="name"/> may not be touched, or "". The folder is named by the hash of
    /// the project (older versions) or by a slug whose .project_root holds the path, lowercased (current ones). With that path,
    /// a CLI anywhere inside the project or above it blocks, as a Claude CLI does.
    /// </summary>
    public static string BlockReason(string name, string? projectRoot, IReadOnlyList<string> cwds)
    {
        if (cwds.Count == 0) return "";
        if (cwds.Contains("*")) return "A Gemini CLI is running and its folder could not be read; close Gemini CLI terminals first.";
        const string here = "A Gemini CLI is running in the project of this session.";
        var root = (projectRoot ?? "").TrimEnd('\\');
        foreach (var cwd in cwds.Select(c => c.TrimEnd('\\')))
        {
            if (StorageInventory.Under(cwd, root) || StorageInventory.Under(root, cwd)) return here;
            // the root of a drive keeps its backslash
            if (name.Equals(ProjectHash(cwd), StringComparison.OrdinalIgnoreCase) || name.Equals(ProjectHash(cwd + '\\'), StringComparison.OrdinalIgnoreCase))
                return here;
        }
        return root.Length > 0 || Hash().IsMatch(name) ? "" : "A Gemini CLI is running and the project of this session is not known; close Gemini CLI terminals first.";
    }
}
