using System.Text.Json;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>The title of an Antigravity chat, asked of the Chats list and of the Storage inventory over one fake data folder.</summary>
public sealed class AgyTitlesTests : IDisposable
{
    private const string Chat = "e843a679-0000-4000-8000-000000000001", Parent = "d6e60000-0000-4000-8000-000000000002";
    private readonly AntigravityFixture fx = new();

    public void Dispose() => fx.Dispose();

    private string Data => fx.At("agy");

    private void Write(string relative, string text) => fx.Temp.Write(Path.Combine("agy", relative), text);

    private void Conversation(string id = Chat) => Write($@"conversations\{id}.db", "x");

    private void Summaries(string title, string preview, string parent, string agentName)
    {
        Directory.CreateDirectory(Data);
        CodexFixture.Execute(Path.Combine(Data, "conversation_summaries.db"),
            "create table conversation_summaries (conversation_id text, title text, preview text, last_modified_time text, workspace_uris text, " +
            "status text, parent_conversation_id text, agent_name text);" +
            $"insert into conversation_summaries values ('{Chat}', '{title}', '{preview}', '', '[]', 'IDLE', '{parent}', '{agentName}')");
    }

    private void Role(string descriptor) =>
        Write($@"brain\{Parent}\.system_generated\subagents\{Chat}.json", $$"""{"conversationId":"{{Chat}}","subagentDescriptor":{{descriptor}}}""");

    private void Transcript(params string[] lines) =>
        Write($@"brain\{Chat}\.system_generated\logs\transcript.jsonl", string.Concat(lines.Select(l => l + "\n")));

    private static string Step(string type, string content) => JsonSerializer.Serialize(new { type, content });

    // both lists must say the same
    private string Title()
    {
        var listed = AgyChats.List(fx.Profile(dataDir: Data)).Single(c => c.ChatId == Chat).Title;
        var roots = new StorageRoots(fx.At("no"), [], [], [new("app", "Antigravity", Data)]);
        Assert.Equal(listed, StorageInventory.Get(roots).Sessions.Single(s => s.Parts.Any(p => p.Path.Contains(Chat))).Title);
        return listed;
    }

    [Fact]
    public void ASubagentIsNamedByTheRoleItsParentGaveIt()
    {
        Conversation();
        Summaries("", "", Parent, "browser");
        Role("""{"typeName":"browser","role":"Facebook Style Researcher"}""");

        Assert.Equal("Facebook Style Researcher", Title());
    }

    [Theory]
    [InlineData("research", null, "Subagent: research")]
    [InlineData("", """{"typeName":"image-generator"}""", "Subagent: image-generator")]
    [InlineData("self", "not json", "Subagent: self")]
    public void ASubagentWithoutARoleIsNamedByItsKind(string agentName, string? descriptor, string expected)
    {
        Conversation();
        Summaries("", "", Parent, agentName);
        if (descriptor is not null) Role(descriptor);

        Assert.Equal(expected, Title());
    }

    [Fact]
    public void ATitleOfTheSummariesComesBeforeEverythingElse()
    {
        Conversation();
        Summaries("", "Preview text", Parent, "browser");
        Role("""{"role":"Researcher"}""");

        Assert.Equal("Preview text", Title());
    }

    [Fact]
    public void WithoutASummariesDatabaseTheFirstRequestNamesTheChat()
    {
        Conversation();
        Transcript(
            Step("SYSTEM_MESSAGE", "hello"),
            "not json",
            Step("USER_INPUT", "<USER_REQUEST>\n\nremove C:\\Windows.old nhanh\nthen say so</USER_REQUEST><ADDITIONAL_METADATA>x</ADDITIONAL_METADATA>"),
            Step("USER_INPUT", "a later one"));

        Assert.Equal(@"remove C:\Windows.old nhanh", Title());
    }

    [Fact]
    public void ABrainDocumentComesBeforeTheTranscript()
    {
        Conversation();
        Write($@"brain\{Chat}\walkthrough.md", "# The walkthrough");
        Transcript(Step("USER_INPUT", "asked"));

        Assert.Equal("The walkthrough", Title());
    }

    [Fact]
    public void ALongFirstRequestIsCutTo80Characters()
    {
        Conversation();
        Transcript(Step("USER_INPUT", new string('a', 200)));

        Assert.Equal(new string('a', 79) + "…", Title());
    }

    [Fact]
    public void AChatWithNoStepIsUntitledNotNamedByItsId()
    {
        Conversation();
        Summaries("", "", "", "");

        Assert.Equal("Untitled chat", Title());
    }

    [Fact]
    public void OnlyTheStartOfATranscriptIsRead()
    {
        Conversation();
        Transcript([.. Enumerable.Repeat(Step("SYSTEM_MESSAGE", "x"), 50), Step("USER_INPUT", "too far")]);

        Assert.Equal("Untitled chat", Title());
    }
}
