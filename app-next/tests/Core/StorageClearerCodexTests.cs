using System.Text.Json.Nodes;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>Clear of a Codex chat against a fake app-server; the one real run is opt-in (see the last test).</summary>
public sealed class StorageClearerCodexTests : IDisposable
{
    private const string Thread = "01a26085-59ea-7a53-92b6-d6ce64e7330a";
    private readonly StorageFixture f = new();
    private readonly Fake codex = new();

    public void Dispose() => f.Dispose();

    private sealed class Fake : ICodexReset
    {
        public readonly List<string> Log = [], Homes = [];
        public string Mode = "paginated";
        public int Turns = 2;
        public bool Old, MigrationFails;
        public string? Fails;
        public Action? OnResume;

        public ICodexResetServer Open(string codexHome)
        {
            Log.Add("open");
            Homes.Add(codexHome);
            return new Server(this);
        }

        public void Migrate(string codexHome, string threadId)
        {
            Log.Add("migrate");
            Homes.Add(codexHome);
            if (MigrationFails) throw new CodexException("codex migrate-rollouts failed (1): no");
        }

        private sealed class Server(Fake fake) : ICodexResetServer
        {
            public JsonNode? Call(string method, JsonObject parameters)
            {
                if (method == "thread/revert" && parameters.Count == 0)
                    throw new CodexException(fake.Old ? "failed: Invalid request: unknown variant `thread/revert`" : "failed: Invalid request: missing field `threadId`");
                fake.Log.Add(method == "thread/revert" ? $"{method} {parameters["beforeTurnId"]}" : method);
                if (method == fake.Fails) throw new CodexException($"codex app-server: {method} failed: broken");
                if (method == "thread/resume") fake.OnResume?.Invoke();
                return method switch
                {
                    "thread/read" => new JsonObject { ["thread"] = new JsonObject { ["historyMode"] = fake.Mode } },
                    "thread/turns/list" => new JsonObject { ["data"] = new JsonArray([.. Enumerable.Range(1, fake.Turns).Take(1).Select(n => (JsonNode)new JsonObject { ["id"] = $"turn-{n}" })]) },
                    _ => new JsonObject(),
                };
            }

            public void Dispose() => fake.Log.Add("close");
        }
    }

    private static StorageSession Session() =>
        new("codex:" + Thread, "codex", Thread, "A chat", @"D:\p", null, 100, [], [new("Default", "Default")]);

    private StorageRoots Roots => f.Roots with { CodexHomes = [new("Default", "Default", f.In("codex"))] };

    private StorageResult Clear(StorageGuardOptions? options = null, CancellationToken cancel = default) =>
        Assert.Single(new StorageClearer(Roots, f.Probes, codex).Clear([Session()], options ?? new(), cancel: cancel));

    [Fact]
    public void APaginatedChatIsResumedAndRevertedBeforeItsFirstTurn()
    {
        var result = Clear();

        Assert.True(result.Ok, result.Reason);
        Assert.True(result.FreesNoSpace);
        Assert.Equal("frees no space; the title stays", result.Reason);
        Assert.Equal(["open", "thread/read", "thread/resume", "thread/turns/list", "thread/revert turn-1", "close"], codex.Log);
        Assert.Empty(f.Recycled);
    }

    [Fact]
    public void ALegacyChatIsMigratedFirst()
    {
        codex.Mode = "legacy";

        Assert.True(Clear().Ok);

        Assert.Equal(["open", "thread/read", "close", "migrate", "open", "thread/resume", "thread/turns/list", "thread/revert turn-1", "close"], codex.Log);
    }

    [Fact]
    public void OnlyTheHomeOfTheChatsProfileIsUsed()
    {
        codex.Mode = "legacy";
        var roots = f.Roots with { CodexHomes = [new("Default", "Default", f.In("codex")), new("work", "work", f.In("codex-work"))] };
        var clearer = new StorageClearer(roots, f.Probes, codex);

        Assert.True(Assert.Single(clearer.Clear([Session() with { Profiles = [new("work", "work")] }], new())).Ok);
        Assert.Equal([f.In("codex-work"), f.In("codex-work"), f.In("codex-work")], codex.Homes);

        codex.Homes.Clear();
        var unknown = Assert.Single(clearer.Clear([Session() with { Profiles = [new("gone", "gone")] }], new()));
        Assert.StartsWith("codex-home-unknown", unknown.Reason);
        Assert.Empty(codex.Homes);
    }

    [Fact]
    public void AFailedMigrationRevertsNothing()
    {
        codex.Mode = "legacy";
        codex.MigrationFails = true;

        var result = Clear();

        Assert.Equal((false, false), (result.Ok, result.Skipped));
        Assert.Contains("migrate-rollouts", result.Reason);
        Assert.Equal(["open", "thread/read", "close", "migrate"], codex.Log);
    }

    [Theory]
    [InlineData(true, 2, "clear-not-available: this Codex version cannot reset a chat")]
    [InlineData(false, 0, "already-empty")]
    public void ThereIsNothingToDo(bool old, int turns, string reason)
    {
        (codex.Old, codex.Turns) = (old, turns);
        codex.Mode = old ? "legacy" : "paginated";

        var result = Clear();

        Assert.Equal((false, true, reason), (result.Ok, result.Skipped, result.Reason));
        Assert.DoesNotContain(codex.Log, c => c == "migrate" || c.StartsWith("thread/revert", StringComparison.Ordinal));
        Assert.Equal("close", codex.Log[^1]);
    }

    [Fact]
    public void ARunningCodexIsRefusedBeforeAnyServerStarts()
    {
        var result = Clear(new(new StorageRunning(Codex: ["default"])));

        Assert.True(result.Skipped);
        Assert.Equal("Close Default first: its app is running.", result.Reason);
        Assert.Empty(codex.Log);
    }

    [Theory]
    [InlineData("thread/read")]
    [InlineData("thread/resume")]
    [InlineData("thread/turns/list")]
    public void TheServerIsStoppedAfterAnError(string failing)
    {
        codex.Fails = failing;

        var result = Clear();

        Assert.Equal((false, false), (result.Ok, result.Skipped));
        Assert.Equal("close", codex.Log[^1]);
        Assert.DoesNotContain(codex.Log, c => c.StartsWith("thread/revert", StringComparison.Ordinal));
    }

    [Fact]
    public void ACancelStopsTheServerBeforeTheRevert()
    {
        using var cancel = new CancellationTokenSource();
        codex.OnResume = cancel.Cancel;

        var result = Clear(cancel: cancel.Token);

        Assert.False(result.Ok);
        Assert.Equal("close", codex.Log[^1]);
        Assert.DoesNotContain(codex.Log, c => c.StartsWith("thread/revert", StringComparison.Ordinal));
    }

    // Opt-in, not part of the check: SWITCHER_CODEX_RESET = "<codex.exe>|<throwaway CODEX_HOME below %TEMP%>|<thread id>,..."
    [Fact]
    public void TheRealCodexResetsAThrowawayChat()
    {
        if (Environment.GetEnvironmentVariable("SWITCHER_CODEX_RESET")?.Split('|') is not [var exe, var home, var threads]) return;
        Assert.StartsWith(Path.GetTempPath(), Path.GetFullPath(home), StringComparison.OrdinalIgnoreCase);
        var sessions = threads.Split(',').Select(id => Session() with { Key = "codex:" + id, Id = id }).ToList();
        var roots = f.Roots with { CodexHomes = [new("Default", "Default", home)] };
        var clearer = new StorageClearer(roots, f.Probes, new CodexExeReset(() => exe));

        var results = clearer.Clear(sessions, new());
        Assert.All(results, r => Assert.True(r.Ok, r.Reason));
        Assert.All(clearer.Clear(sessions, new()), r => Assert.Equal("already-empty", r.Reason));
    }
}
