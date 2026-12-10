using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>
/// One profile change, planned or done. Op is create, rename, delete or move; Name is the label (the new one for a rename).
/// Status: would-do, done, skipped, profile-running, cannot-check or failed. Reason is the message the PowerShell app shows.
/// </summary>
public sealed record ProfileChange(string Op, string Id, string Name, string Path, string Status, string Reason = "");

/// <summary>The shortcuts that carry a profile's name; the host gives the real ones.</summary>
public interface IProfileShortcuts
{
    /// <summary>Removes the shortcuts named after the label and returns their paths.</summary>
    IReadOnlyList<string> Remove(string label);

    void Create(ProfileListItem profile, string directory);

    /// <summary>False where <see cref="Create"/> would refuse: nothing is taken away that cannot be put back.</summary>
    bool CanCreate => true;
}

/// <summary>
/// Creating, renaming, deleting and moving profiles. Every change is a plan, which only reads, and an apply, which checks again
/// before it writes. Files are written through the one <see cref="SafeWriter"/> of the switcher home, and a profile's data is
/// only changed while its app is closed.
/// </summary>
public sealed partial class ProfileWrites(ProfilePaths paths, SettingsStore settings, SafeWriter writer, ProfileGuard guard,
    Regex desktopExe, string switcherHome, IProfileShortcuts? shortcuts = null, Action<string>? log = null,
    Action<string, string>? createJunction = null)
{
    private const string WouldDo = "would-do", Done = "done", Skipped = "skipped", Failed = "failed";
    private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
    private readonly ProfilesList _list = new(paths, settings, () => new Dictionary<string, int>());

    private List<ProfileListItem> Profiles() => _list.Get(skipStatus: true);

    private ProfileListItem? Find(string id) => Profiles().FirstOrDefault(p => Same.Equals(p.Id, id));

    /// <summary>Why a name cannot be used, or null. <paramref name="exceptId"/> is the profile being renamed.</summary>
    public string? NameProblem(string name, string? exceptId = null)
    {
        const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        if (string.IsNullOrWhiteSpace(name)) return "Name cannot be empty.";
        if (Regex.IsMatch(name, "[\\\\/:*?\"<>|\\x00-\\x1f]")) return "Name cannot contain \\ / : * ? \" < > |";
        // Windows silently strips a trailing dot or space, so "Work." would quietly become "Work"
        if (Regex.IsMatch(name, @"^\.|[. ]$")) return "Name cannot start with a dot or end with a dot or space.";
        if (Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\..*)?$", options)) return $"'{name}' is a reserved name on Windows.";
        if (name.Length > 40) return "Name is too long (40 characters max).";
        if (Same.Equals(name, "Add account")) return "'Add account' is the name of the switcher's own shortcut.";
        if (Profiles().Any(p => !Same.Equals(p.Id, exceptId) && (Same.Equals(p.Id, name) || Same.Equals(p.Name, name))))
            return $"A profile named '{name}' already exists.";
        if (string.IsNullOrEmpty(exceptId))
            foreach (var taken in new[] { System.IO.Path.Combine(paths.LocalAppData, ProfilePaths.ProfileDirPrefix + name),
                         System.IO.Path.Combine(paths.ProfileRoot, name) })
                if (Directory.Exists(taken) || File.Exists(taken)) return $"'{name}' is already taken by {taken}.";
        return null;
    }

    /// <summary>New accounts are made before anyone knows which login goes in them: "Account 2", "Account 3", ...</summary>
    public string NextAccountName()
    {
        for (var n = 2; ; n++)
            if (NameProblem($"Account {n}") is null) return $"Account {n}";
    }

    public ProfileChange PlanCreate(string name)
    {
        var problem = NameProblem(name);
        return new("create", name, name, problem is null ? paths.ProfilePath(name) : "", problem is null ? WouldDo : Skipped, problem ?? "");
    }

    /// <summary>The next numbered account; the caller launches it, so it comes up at the sign-in screen.</summary>
    public ProfileChange PlanAddAccount() => PlanCreate(NextAccountName());

    public ProfileChange PlanRename(string id, string newName)
    {
        var problem = Find(id) is null ? "row-gone" : NameProblem(newName, id);
        return new("rename", id, newName, paths.ProfilePath(id), problem is null ? WouldDo : Skipped, problem ?? "");
    }

    /// <summary>Does what a plan row says, after planning it again: a row that no longer holds is returned as it stands now.</summary>
    public ProfileChange Apply(ProfileChange plan)
    {
        var now = plan.Op switch
        {
            "create" => PlanCreate(plan.Name),
            "rename" => PlanRename(plan.Id, plan.Name),
            "delete" => PlanRemove(plan.Id),
            "move" => PlanMove(plan.Id),
            _ => plan with { Status = Skipped, Reason = "not-in-plan" },
        };
        if (now.Status != WouldDo) return now;
        if (!Same.Equals(now.Path, plan.Path)) return now with { Status = Skipped, Reason = "not-in-plan" };
        try
        {
            return now.Op switch
            {
                "create" => Create(now),
                "rename" => Rename(now),
                "delete" => Remove(now),
                _ => Move(now),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return now with { Status = Failed, Reason = ex.Message };
        }
    }

    private static ProfileChange Create(ProfileChange change)
    {
        Directory.CreateDirectory(change.Path);
        return change with { Status = Done };
    }

    // the folder keeps its name (Electron keeps absolute paths inside it): only the label changes
    private ProfileChange Rename(ProfileChange change)
    {
        var removed = shortcuts is { CanCreate: true } ? shortcuts.Remove(Find(change.Id)!.Name) : [];
        SetLabel(change.Id, change.Name);
        var renamed = Find(change.Id)!;
        // shortcuts are named after the label, so put back any just taken away
        foreach (var link in removed) shortcuts!.Create(renamed, System.IO.Path.GetDirectoryName(link)!);
        return change with { Status = Done };
    }

    /// <summary>An empty label, or one equal to the id, removes the entry.</summary>
    public void SetLabel(string id, string? label)
    {
        // the dictionary ignores case and keeps the first spelling of a key, as a PowerShell hashtable does
        var labels = _list.Labels();
        if (string.IsNullOrWhiteSpace(label) || string.Equals(label, id, StringComparison.Ordinal)) labels.Remove(id);
        else labels[id] = label;
        var map = new JsonObject();
        foreach (var (key, value) in labels) map[key] = value;
        var bytes = settings.BytesWith("Labels", map);
        // settings.json keeps its .bak, as the PowerShell app leaves it
        if (File.Exists(settings.Path)) File.Copy(settings.Path, settings.Path + ".bak", overwrite: true);
        writer.WriteBytes(settings.Path, bytes, op: "profile-label");
    }

    private IdleResult Idle(string folder) => guard.TestClaude(folder, desktopExe, paths.DefaultProfilePath);

    private void Log(string message) => log?.Invoke(message);
}
