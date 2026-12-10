using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>The cases of tests\SettingsAtomic.Tests.ps1.</summary>
public class SettingsTests
{
    [Fact]
    public void WritesThroughATempFileAndKeepsBak()
    {
        using var temp = new TempFolder();
        var path = Path.Combine(temp.Path, "switcher", "settings.json");
        var store = new SettingsStore(path);

        store.Set("A", "one");
        Assert.True(File.Exists(path));
        Assert.False(File.Exists(path + ".bak"));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp*"));
        Assert.Equal("one", store.GetString("A"));
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, File.ReadAllBytes(path)[..3]);

        var before = File.ReadAllText(path);
        store.Set("B", "two");
        Assert.Equal("one", store.GetString("a"));
        Assert.Equal("two", store.GetString("B"));
        Assert.Equal(before, File.ReadAllText(path + ".bak"));

        var live = File.ReadAllText(path);
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => store.Set("C", "three"));
        Assert.Equal(live, File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp*"));
    }

    [Fact]
    public void ALockedFileIsNotOverwritten()
    {
        using var temp = new TempFolder();
        var path = temp.Write("settings.json", "{\"A\":\"one\",\"B\":\"two\"}");
        var before = File.ReadAllText(path);
        var waits = 0;
        var store = new SettingsStore(path, () => waits++);
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => store.Set("C", "three"));
            Assert.Equal(3, waits);
            Assert.Null(store.Get("A"));
        }
        Assert.Equal(before, File.ReadAllText(path));

        // the lock goes away after the first retry
        var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        new SettingsStore(path, held.Dispose).Set("C", "three");
        Assert.Equal("one", store.GetString("A"));
        Assert.Equal("two", store.GetString("B"));
        Assert.Equal("three", store.GetString("C"));
    }

    [Fact]
    public void KeepsNestedValuesAndReplacesADamagedFile()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("vi-VN");
        try
        {
            using var temp = new TempFolder();
            var path = temp.Write("settings.json", "{\"labels\":{\"X\":\"Đề án\"},\"ratio\":0.5}");
            var store = new SettingsStore(path);
            store.Set("Labels", new JsonObject { ["Y"] = "Two" });
            var text = File.ReadAllText(path);
            Assert.Contains("0.5", text);
            Assert.Equal("Two", store.Get("LABELS")!["Y"]!.GetValue<string>());

            File.WriteAllText(path, "not json", Encoding.UTF8);
            Assert.Null(store.Get("ratio"));
            store.Set("A", 1);
            Assert.Equal(1, store.Get("A")!.GetValue<int>());
            Assert.Equal("not json", File.ReadAllText(path + ".bak"));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void TheStoreIsTheOneWrittenToLast()
    {
        using var temp = new TempFolder();
        var profile = Path.Combine(temp.Path, "p");
        var paths = new ProfilePaths(temp.Path, @"C:\none", msix: false);
        Assert.Null(paths.CodeSessionStore(profile, false));

        var old = Directory.CreateDirectory(Path.Combine(profile, "claude-code-sessions", "a", "o1"));
        var now = Directory.CreateDirectory(Path.Combine(profile, "claude-code-sessions", "b", "o2"));
        Directory.SetLastWriteTimeUtc(old.FullName, DateTime.UtcNow.AddDays(-1));
        Assert.Equal(now.FullName, paths.CodeSessionStore(profile, false));
    }
}
