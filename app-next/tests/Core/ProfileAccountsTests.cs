using System.Text;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>Who a profile is signed in as, from temp files with made-up accounts.</summary>
public sealed class ProfileAccountsTests : IDisposable
{
    private const string Mine = "11111111-1111-1111-1111-111111111111", Other = "22222222-2222-2222-2222-222222222222";
    private readonly TempFolder tmp = new();

    public void Dispose() => tmp.Dispose();

    private string Write(string relative, string text)
    {
        var file = Path.Combine(tmp.Path, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        return file;
    }

    private void Chat(string account, int daysOld) =>
        File.SetLastWriteTimeUtc(Write($@"sessions\{account}\org\local_{daysOld}.json", "{}"), DateTime.UtcNow.AddDays(-daysOld));

    private string Sessions => Path.Combine(tmp.Path, "sessions");

    [Fact]
    public void ClaudeCodeGivesItsAccountAndNothingElse()
    {
        var file = Write(".claude.json", """{"mcpServers":{"x":{"env":{"K":"hidden"}}},"oauthAccount":{"accountUuid":"MINE","emailAddress":"ada@example.test","displayName":"Ada"}}""".Replace("MINE", Mine));

        // the CLI keeps the file open while it writes
        using var held = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);

        Assert.Equal(new ClaudeCodeAccount(Mine, "ada@example.test", "Ada"), ProfileAccounts.ClaudeCode(file));
        Assert.Equal("ada@example.test", ProfileAccounts.ClaudeCode(file)!.Text);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{"oauthAccount":"x"}""")]
    [InlineData("""{"oauthAccount":{"emailAddress":"ada@example.test"}}""")]
    public void ClaudeCodeWithoutAnAccountGivesNothing(string json)
    {
        Assert.Null(ProfileAccounts.ClaudeCode(Write(".claude.json", json)));
        Assert.Null(ProfileAccounts.ClaudeCode(Path.Combine(tmp.Path, "missing.json")));
    }

    [Fact]
    public void AClaudeProfileShowsTheAccountOfItsNewestChatsWhenTheCliIsOnIt()
    {
        var cli = new ClaudeCodeAccount(Mine, "ada@example.test", null);
        var known = Known(cli);
        Assert.Null(ProfileAccounts.ClaudeProfile(Sessions, known));

        Chat(Mine, daysOld: 1);
        Directory.CreateDirectory(Path.Combine(Sessions, Other, "org")); // left behind, empty
        Assert.Equal("ada@example.test", ProfileAccounts.ClaudeProfile(Sessions, known));
        Assert.Null(ProfileAccounts.ClaudeProfile(Sessions, new Dictionary<string, ClaudeCodeAccount>()));
        Assert.Null(ProfileAccounts.ClaudeProfile(null, known));

        // the profile moved to another account since: its old chats do not name it
        Chat(Other, daysOld: 0);
        Assert.Null(ProfileAccounts.ClaudeProfile(Sessions, known));
    }

    [Fact]
    public void AnOrganisationFolderThatLeadsNowhereDoesNotHideTheAccount()
    {
        Chat(Mine, daysOld: 0);
        var gone = Directory.CreateDirectory(Path.Combine(tmp.Path, "gone")).FullName;
        Junction.Create(Path.Combine(Sessions, Other, "dead"), gone);
        Directory.Delete(gone);

        Assert.Equal("ada@example.test", ProfileAccounts.ClaudeProfile(Sessions, Known(new(Mine, "ada@example.test", null))));
    }

    private SettingsStore Settings => new(Path.Combine(tmp.Path, "settings.json"));

    private IReadOnlyDictionary<string, ClaudeCodeAccount> Known(ClaudeCodeAccount? cli, bool write = true) =>
        ProfileAccounts.Remember(Settings, cli, write);

    [Fact]
    public void AnAccountTheCliWasOnIsRememberedAndTheCurrentOneWins()
    {
        Settings.Set("Labels", new System.Text.Json.Nodes.JsonObject { ["Default"] = "Main" });
        Known(new(Mine, "ada@example.test", "Ada"));
        var known = Known(new(Other, "bob@example.test", null));

        Assert.Equal("ada@example.test", known[Mine].Text);
        Assert.Equal("bob@example.test", known[Other].Text);
        Assert.Equal("Main", (string?)Settings.Get("Labels")!["Default"]);
        // two fields for each account, no more
        Assert.Equal("""{"email":"ada@example.test","displayName":"Ada"}""", Settings.Get("ClaudeAccounts")![Mine]!.ToJsonString());

        Assert.Equal("new@example.test", Known(new(Mine, "new@example.test", "Ada"))[Mine].Text);
        Assert.Equal("new@example.test", Known(null)[Mine].Text);
    }

    [Fact]
    public void ARememberedAccountNamesItsProfileWhileTheCliIsOnAnother()
    {
        Known(new(Mine, "ada@example.test", null));
        Chat(Mine, daysOld: 0);

        Assert.Equal("ada@example.test", ProfileAccounts.ClaudeProfile(Sessions, Known(new(Other, "bob@example.test", null))));
    }

    [Fact]
    public void NothingIsWrittenWhileWritesAreBlockedOrNothingChanged()
    {
        var cli = new ClaudeCodeAccount(Mine, "ada@example.test", "Ada");

        Assert.Equal("ada@example.test", Known(cli, write: false)[Mine].Text);
        Assert.False(File.Exists(Settings.Path));

        Known(cli);
        File.SetLastWriteTimeUtc(Settings.Path, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Known(cli);
        Assert.Equal(2026, File.GetLastWriteTimeUtc(Settings.Path).Year);
        Assert.Equal(1, File.GetLastWriteTimeUtc(Settings.Path).Month);
    }

    [Theory]
    [InlineData("model_provider = \"codex_local_access\"\n[model_providers.x]\nbearer = \"hidden\"", "API key")]
    [InlineData("  model_provider='azure' # comment", "API key")]
    [InlineData("model_provider = \"openai\"", null)]
    [InlineData("model = \"gpt\"\n[profiles.a]\nmodel_provider = \"azure\"", null)]
    public void CodexSaysApiKeyForAProviderOfItsOwn(string toml, string? expected)
    {
        var home = Path.GetDirectoryName(Write(@"codex\config.toml", toml))!;
        Assert.Equal(expected, ProfileAccounts.Codex(home));
        Assert.Null(ProfileAccounts.Codex(Path.Combine(tmp.Path, "missing")));
    }

    // field number, then the length and the bytes (all short here)
    private static byte[] Field(int number, byte[] value) => [(byte)(number << 3 | 2), (byte)value.Length, .. value];
    private static byte[] Field(int number, string value) => Field(number, Encoding.UTF8.GetBytes(value));

    private string State(params (string Key, string Value)[] rows)
    {
        var data = Path.Combine(tmp.Path, "agy");
        var file = Write(@"agy\User\globalStorage\state.vscdb", "");
        File.Delete(file);
        // fake keys and values only, none with a quote
        CodexFixture.Execute(file, "create table ItemTable (key text unique, value blob); " +
            string.Concat(rows.Select(r => $"insert into ItemTable values ('{r.Key}', '{r.Value}');")));
        return data;
    }

    private static string Status(params byte[][] identity)
    {
        var inner = Convert.ToBase64String(identity.SelectMany(b => b).ToArray());
        return Convert.ToBase64String(Field(1, [.. Field(1, "userStatusSentinelKey"), .. Field(2, Field(1, inner))]));
    }

    [Fact]
    public void AntigravityGivesTheEmailElseTheNameOfItsUserStatus()
    {
        var data = State(("antigravityUnifiedStateSync.userStatus", Status(Field(3, "Ada Lovelace"), Field(7, "ada@example.test"))));
        Assert.Equal("ada@example.test", ProfileAccounts.Antigravity(data));

        File.Delete(Path.Combine(data, @"User\globalStorage\state.vscdb"));
        Assert.Equal("Ada Lovelace", ProfileAccounts.Antigravity(State(("antigravityUnifiedStateSync.userStatus", Status(Field(3, "Ada Lovelace"))))));
    }

    [Fact]
    public void AntigravityWithoutAUserStatusGivesNothing()
    {
        Assert.Null(ProfileAccounts.Antigravity(State(("antigravityUnifiedStateSync.oauthToken", "never read"))));
        Assert.Null(ProfileAccounts.Antigravity(Path.Combine(tmp.Path, "missing")));
        Assert.Null(ProfileAccounts.Antigravity(null));
    }
}
