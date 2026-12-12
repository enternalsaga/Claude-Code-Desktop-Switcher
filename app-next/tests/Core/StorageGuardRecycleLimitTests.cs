using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>UI-45: the longest path that still goes to the Recycle Bin (spike: 259 is kept, 260 is deleted for good).</summary>
public sealed class StorageGuardRecycleLimitTests : IDisposable
{
    private const int Limit = 257;
    private readonly TempFolder temp = new();

    public void Dispose() => temp.Dispose();

    private static StorageVolume Fine(string _) => new(DriveType.Fixed, false, 0, 1000);

    private static StorageSession One(StoragePart part) =>
        new("claude:a", "claude", "a", "t", null, null, 0, [part], [], new StorageFlags(), null, "");

    // a path of exactly the wanted length that does not exist, so the guard measures the part path itself
    private string Missing(int length)
    {
        var head = Path.Combine(temp.Path, "x");
        return head + new string('y', length - head.Length);
    }

    [Theory]
    [InlineData(Limit - 1, true)]
    [InlineData(Limit, true)]
    [InlineData(Limit + 1, false)]
    [InlineData(259, false)]
    public void APartPathAtTheLimitIsKeptAndOneOverIsRefused(int length, bool recyclable)
    {
        var path = Missing(length);
        Assert.Equal(length, path.Length);

        var why = StorageGuard.NotRecyclable(One(new StoragePart("cli-dir", path, "dir")), Fine);

        Assert.Equal(recyclable, why == "");
        if (!recyclable) Assert.Contains("path is too long", why);
    }

    [Theory]
    [InlineData(Limit, true)]
    [InlineData(Limit + 1, false)]
    public void ALongFileInsideAShortFolderCountsByItsOwnPath(int length, bool recyclable)
    {
        var folder = Path.Combine(temp.Path, "session");
        var file = Path.Combine(folder, new string('f', length - folder.Length - 1));
        Directory.CreateDirectory(folder);
        File.WriteAllText(file, "x");
        Assert.Equal(length, file.Length);

        var why = StorageGuard.NotRecyclable(One(new StoragePart("cli-dir", folder, "dir")), Fine);

        Assert.Equal(recyclable, why == "");
    }
}
