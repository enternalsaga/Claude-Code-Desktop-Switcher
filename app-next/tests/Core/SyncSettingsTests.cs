using System.Text.Json;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>The registry is a double, the settings file and the "Drive" are temp folders. Tokens and labels are made up.</summary>
public sealed class SyncSettingsTests : IDisposable, IDriveFsSource
{
    private readonly TempFolder tmp = new();
    private readonly SettingsStore store;
    private readonly SyncSettings sync;
    private string? preferences;
    private List<string> volumes = [];

    public SyncSettingsTests()
    {
        store = new SettingsStore(Path.Combine(tmp.Path, "settings.json"));
        sync = new SyncSettings(store, this);
    }

    public void Dispose() => tmp.Dispose();

    public string? ReadPreferences() => preferences;
    public string VolumeLabel(string mount) => "label-of-" + Path.GetFileName(mount.TrimEnd('\\'));
    public IReadOnlyList<string> DriveVolumes() => volumes;

    private string Folder(params string[] parts) => Directory.CreateDirectory(Path.Combine([tmp.Path, .. parts])).FullName;

    private static string Prefs(params (string Token, string? Mount)[] entries) => JsonSerializer.Serialize(new
    {
        per_account_preferences = entries.Select(e => new { key = e.Token, value = e.Mount is null ? (object)new { } : new { mount_point_path = e.Mount } }),
    });

    [Fact]
    public void Accounts_and_their_My_Drive_are_found()
    {
        var a = Folder("mountA");
        Folder("mountA", "My Drive");
        var b = Folder("mountB");
        var vietnamese = Folder("mountB", "Drive c" + (char)0x1EE7 + "a t" + (char)0x00F4 + "i");
        var c = Folder("mountC");
        foreach (var name in new[] { ".shortcut-targets-by-id", "Other computers", "Shared drives", "Zeta", "Alpha" }) Folder("mountC", name);
        var d = Folder("mountD");
        preferences = Prefs(("1", a), ("2", b), ("3", c), ("4", d), ("5", "q"));

        var got = sync.Accounts();
        Assert.Equal([Path.Combine(a, "My Drive"), vietnamese, Path.Combine(c, "Alpha"), null, null], got.Select(x => x.MyDrive));
        Assert.Equal(("1", a, "label-of-mountA", @"Q:\"), (got[0].Token, got[0].MountPoint, got[0].Label, got[4].MountPoint));

        foreach (var broken in new[] { null, "this is not json", """{"per_account_preferences":[{"key":"x"},{"value":{"mount_point_path":"Q"}},"junk"]}""" })
        {
            preferences = broken;
            Assert.Empty(sync.Accounts());
        }

        // an account on Drive's default letter has no mount path
        preferences = Prefs(("1", null), ("2", b));
        volumes = [b, a];
        Assert.Equal([("1", a), ("2", b)], sync.Accounts().Select(x => (x.Token, x.MountPoint)));
        volumes = [b, a, c];
        Assert.Equal("2", Assert.Single(sync.Accounts()).Token);
        preferences = Prefs(("1", null), ("2", null));
        volumes = [a];
        Assert.Empty(sync.Accounts());
    }

    [Fact]
    public void The_sync_folder_comes_from_the_custom_path_else_the_account()
    {
        var mount = Folder("mountA");
        var myDrive = Folder("mountA", "My Drive");
        preferences = Prefs(("1", mount));
        Assert.Equal(new SyncRoot(null, null, "no-settings"), sync.Root());

        var custom = Folder("custom");
        sync.Set("CustomPath", custom);
        Assert.Equal(new SyncRoot(custom, "custom", null), sync.Root());
        foreach (var gone in new[] { Path.Combine(tmp.Path, "gone"), @"relative\path" })
        {
            sync.Set("CustomPath", gone);
            Assert.Equal("custom-missing", sync.Root().Reason);
        }
        sync.Set("CustomPath", null);
        sync.Set("DriveAccountToken", "1");
        Assert.Equal(new SyncRoot(Path.Combine(myDrive, "HarnessSync"), "drive", null), sync.Root());
        Assert.False(Directory.Exists(sync.Root().Path));
        sync.Set("Folder", "Mine");
        Assert.Equal(Path.Combine(myDrive, "Mine"), sync.Root().Path);
        sync.Set("DriveAccountToken", "9");
        Assert.Equal("token-not-mounted", sync.Root().Reason);

        Assert.Equal("9", store.GetString("Sync.DriveAccountToken"));
        Assert.Throws<ArgumentException>(() => sync.Set("bad name", "x"));
        Assert.Throws<ArgumentException>(() => sync.Set("Folder", @"..\evil"));
    }

    [Fact]
    public void The_machine_id_is_made_once()
    {
        var first = sync.Machine();
        Assert.Equal(first, sync.Machine());
        Assert.Equal(Environment.MachineName, first.Name);
        Assert.Equal(first.Id, store.GetString("Sync.MachineId"));
        store.Set("Sync.MachineId", "not-a-guid");
        Assert.True(Guid.TryParse(sync.Machine().Id, out _));
    }

    [Fact]
    public void Path_roots_are_full_paths_under_plain_names()
    {
        Assert.Empty(sync.PathRoots());
        sync.SetPathRoot("Proj", @"D:\Work\Projects");
        sync.SetPathRoot("my_docs-2", @"E:\Docs\");
        sync.SetPathRoot("proj", @"D:\Elsewhere");
        sync.SetPathRoot("Share", @"\\server\share\proj");
        var roots = sync.PathRoots();
        Assert.Equal((3, @"D:\Elsewhere", @"E:\Docs", @"\\server\share\proj"), (roots.Count, roots["PROJ"], roots["my_docs-2"], roots["Share"]));
        foreach (var name in new[] { "bad name", "a/b", "", "..", "x:y", "a\nb" }) Assert.Throws<ArgumentException>(() => sync.SetPathRoot(name, @"D:\x"));
        foreach (var path in new[] { @"relative\path", @".\x", "D:x", @"\rooted", @"D:\a\..\b", "D:\\a\nb", "", @"D:\a:b" })
            Assert.Throws<ArgumentException>(() => sync.SetPathRoot("Bad", path));
        Assert.False(sync.PathRoots().ContainsKey("Bad"));
    }
}
