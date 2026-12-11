using Switcher.Core;

namespace Switcher.Tests.Core;

public sealed class StorageLastMessageTests : IDisposable
{
    private readonly TempFolder temp = new();

    public void Dispose() => temp.Dispose();

    private static long At(string text) => DateTimeOffset.Parse(text, System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();

    private static StorageSession Codex(long? updated, params StoragePart[] parts) =>
        new("codex:a", "codex", "a", "t", null, updated, 0, parts, [], new StorageFlags(), null, "");

    [Fact]
    public void ACodexChatIsDatedByTheLastLineOfItsRolloutNotByItsRow()
    {
        var rollout = temp.Write("rollout.jsonl", """{"timestamp":"2026-12-01T10:00:00Z","type":"response_item"}""" + "\n");

        var at = StorageInventory.LastMessage(Codex(At("2026-12-11T00:00:00Z"), new StoragePart("rollout", rollout, "file")));

        Assert.Equal(At("2026-12-01T10:00:00Z"), at);
    }

    [Fact]
    public void WithoutAReadableRolloutTheRowTimeStands()
    {
        var at = StorageInventory.LastMessage(Codex(5, new StoragePart("rollout", Path.Combine(temp.Path, "gone.jsonl"), "file")));

        Assert.Equal(5, at);
    }
}
