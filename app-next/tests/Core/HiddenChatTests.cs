using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>UI-57: chats Claude Desktop does not show, because of a parent link an older SessionJanus wrote.</summary>
public sealed class HiddenChatTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("switcher-hidden-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private void Record(string id, string links = "") => File.WriteAllText(
        Path.Combine(Directory.CreateDirectory(Path.Combine(root, "acc", "org")).FullName, id + ".json"),
        $"{{\"sessionId\":\"{id}\",\"lastActivityAt\":9{links}}}");

    private static string Old(string by) => $",\"spawnedFrom\":{{\"sessionId\":\"{by}\",\"sideSession\":true,\"title\":\"x\"}}";

    private static string Desktop(string by) => $",\"spawnedFrom\":{{\"sessionId\":\"{by}\",\"sideSession\":true,\"taskId\":\"task_1\"}}";

    private static string Under(string id) => $",\"displayParentSessionId\":\"{id}\"";

    private string[] Hidden() => ClaudeChats.List(root).Where(c => c.HiddenInDesktop).Select(c => c.ChatId).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public void TheOldWritersLinkHidesAChatAndTheChatsUnderIt()
    {
        Record("local_top");
        Record("local_old", Old("local_top"));
        Record("local_below", Desktop("local_old"));
        Record("local_placed", Under("local_below"));
        Record("local_fine", Desktop("local_top"));

        Assert.Equal(["local_below", "local_old", "local_placed"], Hidden());
    }

    [Theory]
    [InlineData(",\"lineageDetached\":true")]
    [InlineData(",\"displayParentSessionId\":\"local_top\"")]
    [InlineData(",\"lineageDetached\":true,\"lineageDetachedBy\":\"user\",\"displayParentSessionId\":\"local_top\"")]
    public void AnOldLinkHidesHoweverTheChatWasPlacedSince(string since)
    {
        Record("local_top");
        Record("local_old", Old("local_top") + since);

        Assert.Equal(["local_old"], Hidden());
    }

    [Fact]
    public void ALoopHidesItsChatsAndWhatIsUnderThem()
    {
        Record("local_a", Desktop("local_b"));
        Record("local_b", Desktop("local_a"));
        Record("local_c", Desktop("local_a"));
        Record("local_top");

        Assert.Equal(["local_a", "local_b", "local_c"], Hidden());
    }
}
