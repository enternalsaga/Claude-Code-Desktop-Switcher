using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>A junction whose target is gone, in the folders that are scanned. All in a temp folder.</summary>
public sealed class DanglingJunctionTests : IDisposable
{
    private const string Listed = "11111111-1111-1111-1111-111111111111", Unlisted = "22222222-2222-2222-2222-222222222222";

    private readonly TempFolder tmp = new();

    public void Dispose() => tmp.Dispose();

    private string At(string relative) => Path.Combine(tmp.Path, relative);

    private void Dangling(string relative)
    {
        var target = Directory.CreateDirectory(At("gone-" + Guid.NewGuid().ToString("N"))).FullName;
        Directory.CreateDirectory(Path.GetDirectoryName(At(relative))!);
        Junction.Create(At(relative), target);
        Directory.Delete(target);
    }

    [Fact]
    public void The_scans_skip_it_and_keep_everything_else()
    {
        tmp.Write(@"store\claude-code-sessions\account\org\local_a.json", $"{{\"cliSessionId\":\"{Listed}\"}}");
        // at both levels a record folder is listed at
        Dangling(@"store\claude-code-sessions\broken-account");
        Dangling(@"store\claude-code-sessions\account\broken-org");
        tmp.Write($@"home\projects\p\{Unlisted}.jsonl", "{\"type\":\"user\",\"message\":{\"content\":\"hello\"}}");
        Dangling(@"home\projects\broken");
        var root = At(@"store\claude-code-sessions");

        // a whole record folder that is one, as a profile's shared folder can be
        Dangling(@"other\claude-code-sessions");

        Assert.Equal([Listed], MissingChats.ListedIndex([At(@"other\claude-code-sessions"), root]).Keys);

        var log = new List<string>();
        var missing = MissingChats.FindClaude("Default", root, [root], At("home"), log: log.Add);
        Assert.Empty(log);
        Assert.Equal((Unlisted, "no-record"), (Assert.Single(missing).Id, missing[0].Reason));

        var store = new ProfilePaths(At("Local"), At("store"), msix: false).CodeSessionStore(At("store"), isDefault: true);
        Assert.Equal(At(@"store\claude-code-sessions\account\org"), store);
    }
}
