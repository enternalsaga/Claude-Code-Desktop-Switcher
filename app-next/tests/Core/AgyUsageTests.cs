using System.Diagnostics;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>The quota from a fake agy: the real one is never run.</summary>
public sealed class AgyUsageTests : IDisposable
{
    /// <summary>The shape "agy usage --json" of 1.5.29 answers with; the 5-hour window of the second group is unused.</summary>
    internal const string Answer = """
        {"conversation_id":"c","status":"SUCCESS","response":"text","command":{"name":"usage","data":{"description":"d","groups":[
          {"name":"Gemini Models","description":"d","buckets":[
            {"id":"gemini-weekly","name":"Weekly","window":"weekly","remaining_fraction":0.75,"reset_time":"2026-12-13T01:21:21Z"},
            {"id":"gemini-5h","name":"Five hour","window":"5h","remaining_fraction":1,"reset_time":"2026-12-11T18:28:15Z"}]},
          {"name":"Claude and GPT models","buckets":[
            {"id":"3p-weekly","window":"weekly","remaining_fraction":0.5,"reset_time":"2026-12-12T00:00:00Z"},
            {"id":"3p-5h","window":"5h","remaining_fraction":1}]}]}}}
        """;

    private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);
    private readonly TempFolder tmp = new();
    private readonly List<ProcessStartInfo> runs = [];
    private Func<AgyOutput> answer = () => new(0, Answer);
    private string? exe = @"C:\agy\agy.exe";

    public void Dispose() => tmp.Dispose();

    private AgyUsage Usage => new(() => exe, (info, timeout) =>
    {
        Assert.Equal(TimeSpan.FromSeconds(15), timeout);
        runs.Add(info);
        return answer();
    }, Path.Combine(tmp.Path, "agy-quota"));

    private AgyProfile App => new("app", "Antigravity", "a.exe", null, "d", null, "app");

    private AgyProfile Work(bool signedIn)
    {
        var home = Directory.CreateDirectory(Path.Combine(tmp.Path, ".agy-profiles", "Work", "home")).FullName;
        if (signedIn) tmp.Write(@".agy-profiles\Work\home\.gemini\antigravity-cli\antigravity-oauth-token", "x");
        return new("Work", "Work", "a.exe", null, "d", null, "app", false, home, "e");
    }

    private ProfileQuota Quota(AgyProfile profile, DateTime at) => new QuotaService().Read("antigravity", Usage.Quota(profile), at);

    [Fact]
    public void TheGeminiGroupIsTheProfilesQuotaAndTheOthersAreKept()
    {
        Assert.Null(Usage.Refresh(App, Now));

        var quota = Quota(App, Now);
        Assert.Equal(new ProfileQuota("antigravity", "app", "agy-usage", "2026-12-11T12:00:00Z",
            new(0, "2026-12-11T18:28:15Z"), new(25, "2026-12-13T01:21:21Z"), false, ""), quota);
        var other = AgyUsage.Read(Usage.CacheFile(App))!.Groups[1];
        Assert.Equal(("Claude and GPT models", false, 50d), (other.Name, other.Gemini, other.SevenDay!.UsedPercent));
        Assert.Equal(new QuotaWindow(0, null), other.FiveHour);

        Assert.False(Quota(App, Now.AddMinutes(15)).Stale);
        Assert.True(Quota(App, Now.AddMinutes(16)).Stale);
        // reading the kept numbers starts nothing
        Assert.Single(runs);
    }

    [Theory]
    [InlineData("""{"status":"ERROR"}""", 1, "agy could not read the quota. Check that the agy CLI is signed in.")]
    [InlineData("""{"status":"ERROR"}""", 0, "agy could not read the quota. Check that the agy CLI is signed in.")]
    [InlineData("not json", 0, "agy gave an answer that could not be read")]
    [InlineData("""{"status":"SUCCESS","command":{}}""", 0, "agy gave an answer that could not be read")]
    public void AFailureKeepsTheLastGoodReading(string text, int exit, string note)
    {
        Usage.Refresh(App, Now);
        var kept = File.ReadAllText(Usage.CacheFile(App)!);

        answer = () => new(exit, text);

        Assert.Equal(note, Usage.Refresh(App, Now.AddHours(1)));
        Assert.Equal(kept, File.ReadAllText(Usage.CacheFile(App)!));
    }

    [Fact]
    public void ATimeoutOrAMissingCliSaysSoAndKeepsNothing()
    {
        answer = () => throw new TimeoutException();
        Assert.Equal("agy did not answer in time", Usage.Refresh(App, Now));

        exe = null;
        Assert.Equal("agy is not installed", Usage.Refresh(App, Now));
        Assert.Equal("no reading yet", Quota(App, Now).Note);
        Assert.Equal("not available", Quota(new("ide", "IDE", "a.exe", null, "d", null, "ide"), Now).Note);
    }

    [Fact]
    public void AnAddedAccountIsAskedInItsOwnUserFolderAndOnlyAfterItsSignIn()
    {
        Assert.Equal(AgyUsage.SignInNote, Usage.Refresh(Work(signedIn: false), Now));
        Assert.Empty(runs);

        var work = Work(signedIn: true);
        Assert.Null(Usage.Refresh(work, Now));
        var info = Assert.Single(runs);
        Assert.Equal(["usage", "--json"], info.ArgumentList);
        Assert.Equal(work.IsolatedHome, info.Environment["USERPROFILE"]);
        Assert.Equal(work.IsolatedHome, info.Environment["HOME"]);
        Assert.Equal("1", info.Environment["AGY_CLI_FORCE_FILE_TOKEN_STORAGE"]);
        Assert.False(info.Environment.ContainsKey("JETSKI_OAUTH_TOKEN"));

        answer = () => new(1, "");
        Assert.Equal(AgyUsage.SignInNote, Usage.Refresh(work, Now));
    }

    [Fact]
    public void TheAppOfTheComputerKeepsTheUsersEnvironment()
    {
        var info = AgyUsage.Info("agy.exe", App);

        Assert.Equal(System.Environment.GetEnvironmentVariable("USERPROFILE"), info.Environment["USERPROFILE"]);
        Assert.False(info.Environment.ContainsKey("AGY_CLI_FORCE_FILE_TOKEN_STORAGE"));
    }

    [Fact]
    public void TheCliIsLookedForOnThePathThenWhereItIsInstalled()
    {
        var onPath = tmp.Write(@"bin\agy.exe", "");
        var local = tmp.Write(@"local\agy\bin\agy.exe", "");
        var user = tmp.Write(@"user\.local\bin\agy.exe", "");
        string? Find(string? path) => AgyUsage.FindCli(path, Path.Combine(tmp.Path, "local"), Path.Combine(tmp.Path, "user"));

        Assert.Equal(onPath, Find(Path.GetDirectoryName(onPath) + ";relative"));
        Assert.Equal(local, Find(null));
        File.Delete(local);
        Assert.Equal(user, Find(""));
    }

    // a harmless child that outlives the timeout
    [Fact]
    public void ARunPastItsTimeoutIsEnded()
    {
        var info = AgyUsage.Info(Path.Combine(System.Environment.SystemDirectory, "cmd.exe"), App);
        info.ArgumentList.Clear();
        info.ArgumentList.Add("/c");
        info.ArgumentList.Add("ping -n 30 127.0.0.1");
        var clock = Stopwatch.StartNew();

        Assert.Throws<TimeoutException>(() => AgyUsage.Run(info, TimeSpan.FromMilliseconds(500)));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10));
    }
}
