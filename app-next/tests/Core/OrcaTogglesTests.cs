using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>UI-51D: Orca's two "delete transcripts with workspace" settings. Fake values only.</summary>
public sealed class OrcaTogglesTests : IDisposable
{
    private readonly OrcaFixture orca = new();

    public void Dispose() => orca.Dispose();

    private OrcaToggles Read() => OrcaToggles.Read(orca.Data);

    private const string Agent = "\"deleteAgentTranscriptsWithWorkspace\"", Chats = "\"deleteOrcaChatsWithWorkspace\"",
        Legacy = "\"deleteChatHistoryWithWorkspace\"";

    [Theory]
    [InlineData("true", "true", true, true)]
    [InlineData("true", "false", true, false)]
    [InlineData("false", "true", false, true)]
    [InlineData("false", "false", false, false)]
    public void EachToggleIsOnOrOff(string agent, string chats, bool agentOn, bool chatsOn)
    {
        orca.Settings($"{{{Agent}:{agent},{Chats}:{chats},\"account\":\"fake@example.test\"}}");

        Assert.Equal(new OrcaToggles(agentOn, chatsOn), Read());
    }

    [Fact]
    public void AnAbsentKeyIsOffAsOrcaHasIt()
    {
        orca.Settings("{\"other\":1}");

        Assert.Equal(new OrcaToggles(false, false), Read());
    }

    [Theory]
    // the old key, which Orca turns into both new ones the next time it loads
    [InlineData("{" + Legacy + ":true}")]
    [InlineData("{" + Legacy + ":true," + Agent + ":false," + Chats + ":false}")]
    [InlineData("{" + Legacy + ":true," + Agent + ":true," + Chats + ":false}")]
    public void TheOldKeyTurnsBothOn(string settings)
    {
        orca.Settings(settings);

        Assert.Equal(new OrcaToggles(true, true), Read());
    }

    [Theory]
    [InlineData("\"yes\"")]
    [InlineData("1")]
    [InlineData("null")]
    [InlineData("{}")]
    public void AValueThatIsNoBooleanIsUnknown(string value)
    {
        orca.Settings($"{{{Agent}:{value},{Chats}:true}}");

        Assert.Equal(new OrcaToggles(null, true), Read());
    }

    [Fact]
    public void AnOldKeyThatIsNoBooleanLeavesTheAbsentOnesUnknown()
    {
        orca.Settings($"{{{Legacy}:\"yes\",{Chats}:false}}");

        Assert.Equal(new OrcaToggles(null, false), Read());
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData(null)]
    public void SettingsThatAreNotThereOrNotAnObjectAreUnknown(string? settings)
    {
        orca.Settings(settings);

        Assert.Equal(new OrcaToggles(null, null), Read());
    }

    [Fact]
    public void AnotherSchemaAndAMissingDatabaseAreUnknown()
    {
        Assert.Equal(new OrcaToggles(null, null), Read());

        orca.Profile("local-default", "create table something_else(domain text)");

        Assert.Equal(new OrcaToggles(null, null), Read());
    }

    [Fact]
    public void ALogLeftWithoutItsIndexIsNotOpened()
    {
        var path = orca.Settings($"{{{Agent}:true}}");
        File.WriteAllText(path + "-wal", "left behind");
        File.Delete(path + "-shm");

        Assert.Equal(new OrcaToggles(null, null), Read());
        Assert.False(File.Exists(path + "-shm"));
    }

    [Fact]
    public void TheActiveProfileIsTheOneRead()
    {
        orca.Settings($"{{{Agent}:false}}");
        orca.Settings($"{{{Agent}:true}}", "second");
        orca.Index("""{"activeProfileId":"second","profiles":[{"id":"local-default"},{"id":"second","cloud":{"email":"fake@example.test"}}]}""");

        Assert.Equal(new OrcaToggles(true, false), Read());
    }

    [Theory]
    // an index that cannot be trusted says nothing about which profile is in use
    [InlineData("not json")]
    [InlineData("""{"profiles":[{"id":"local-default"}]}""")]
    [InlineData("""{"activeProfileId":"gone","profiles":[{"id":"local-default"}]}""")]
    [InlineData("""{"activeProfileId":"..","profiles":[{"id":".."}]}""")]
    public void AnIndexThatDoesNotNameAProfileIsUnknown(string index)
    {
        orca.Settings($"{{{Agent}:true}}");
        orca.Index(index);

        Assert.Equal(new OrcaToggles(null, null), Read());
    }
}
