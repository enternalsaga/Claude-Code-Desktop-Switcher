using System.Diagnostics;
using Switcher.Core;

namespace Switcher.Tests.Core;

public class MissingChatsLinkTests
{
    [Fact]
    public void AJunctionWhoseTargetIsGoneDoesNotStopTheScan()
    {
        using var temp = new TempFolder();
        const string cli = "11111111-1111-1111-1111-111111111111";
        temp.Write($@"home\projects\p\{cli}.jsonl", "{}");
        temp.Write(@"sessions\account\org\local_a.json", "{}");
        var target = Directory.CreateDirectory(Path.Combine(temp.Path, "gone")).FullName;
        var link = Path.Combine(temp.Path, "sessions", "account", "dangling");
        using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
               { CreateNoWindow = true, RedirectStandardOutput = true })!)
            mklink.WaitForExit();
        Directory.Delete(target);

        var errors = new List<string>();
        var missing = MissingChats.FindClaude("Default", Path.Combine(temp.Path, "sessions"), [Path.Combine(temp.Path, "sessions")],
            Path.Combine(temp.Path, "home"), log: errors.Add);

        // the junction goes first: the temp folder is removed by walking it
        Directory.Delete(link);
        Assert.Empty(errors);
        Assert.Equal(cli, Assert.Single(missing).Id);
    }
}
