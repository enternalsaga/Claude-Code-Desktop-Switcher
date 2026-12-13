using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>S23: the agy CLI is a profile of Kind "cli". It is made of temp folders and fake processes; agy is never run.</summary>
public sealed class AntigravityCliTests : IDisposable
{
    private const string Id = "11111111-1111-1111-1111-111111111111";
    private static readonly ExportOptions Options = new("x", "machine", "MACHINE", new Dictionary<string, string>());

    private readonly AntigravityFixture fx = new();
    private readonly AgyProfiles profiles;
    private string? agyExe;

    public AntigravityCliTests()
    {
        agyExe = fx.At(@"agy\bin\agy.exe");
        fx.Temp.Write(@"Programs\Antigravity\Antigravity.exe", "");
        fx.Temp.Write(@"Programs\Antigravity IDE\Antigravity IDE.exe", "");
        Directory.CreateDirectory(fx.At("user"));
        profiles = new AgyProfiles(fx.At("Programs"), fx.At("user"), new SettingsStore(fx.At("settings.json")),
            exe => fx.Map.AntigravityProfiles(exe, fresh: true), _ => "1.2.3", () => agyExe);
    }

    public void Dispose() => fx.Dispose();

    private string CliData => fx.At(@"user\.gemini\antigravity-cli");

    private AgyProfile Cli()
    {
        Directory.CreateDirectory(CliData);
        return profiles.Get().Single(p => p.Kind == "cli");
    }

    private void RunAgy() => fx.Processes.Add(new ProcessInfo(300, 1, "agy.exe --dangerously-skip-permissions", agyExe));

    // a bundle of one conversation that lives in that profile
    private string Bundle(AgyProfile from)
    {
        AntigravityFixture.Database(Path.Combine(from.DataDir, "conversations", Id + ".db"),
            AntigravityFixture.Golden("database")["sql"]!);
        var chat = Assert.Single(AgyChats.List(from));
        var bundle = fx.At($"{Guid.NewGuid():N}.zip");
        AgyTransfer.Export(chat, bundle, Options);
        return bundle;
    }

    [Fact]
    public void TheCliIsAProfileOnlyWhereItsFolderIs()
    {
        Assert.Equal(["app", "ide"], profiles.Get().Select(p => p.Id));

        var cli = Cli();

        Assert.Equal(["app", "ide", "cli"], profiles.Get().Select(p => p.Id));
        Assert.Equal(("cli", "Antigravity CLI", agyExe, CliData, "1.2.3", true),
            (cli.Id, cli.Name, cli.Exe, cli.DataDir, cli.Version, cli.IsDefault));
        Assert.Null(cli.Pid);
        Assert.Same(cli.Id, profiles.Resolve("antigravity cli")!.Id);
    }

    [Fact]
    public void WithoutAgyTheProfileHasNoExeAndNothingCountsAsRunning()
    {
        agyExe = null;

        var cli = Cli();

        Assert.Equal(("", (int?)null), (cli.Exe, cli.Pid));
        Assert.True(fx.Guard.TestAntigravity(cli).Idle);
    }

    [Fact]
    public void ARunningAgyShowsAsItsProcessButHoldsNoChatByItself()
    {
        RunAgy();

        var cli = Cli();

        Assert.Equal(300, cli.Pid);
        // the owner keeps agy open all day: each chat is guarded by its own lock, never the profile as a whole
        Assert.True(fx.Guard.TestAntigravity(cli).Idle);
        Assert.All(profiles.Get().Where(p => p.Kind != "cli"), p => Assert.Null(p.Pid));
    }

    [Fact]
    public void TheNameIsReservedAndNothingChangesOrStartsIt()
    {
        Assert.NotNull(profiles.NameProblem("cli"));
        Assert.NotNull(profiles.NameProblem("Antigravity CLI"));
        var cli = Cli();
        var started = new List<string>();
        var app = new AgyApp(profiles, new Opens(started), fx.Guard, fx.LoginLock);

        Assert.Equal("Antigravity CLI runs in a terminal.", Assert.Throws<AgyException>(() => app.Start(cli)).Message);
        Assert.Throws<AgyException>(() => app.Shortcut(cli, fx.At("desktop"), new LauncherCommand("s.ps1", @"C:\Windows", Headless: true)));
        Assert.Throws<AgyException>(() => profiles.Rename(cli, "Terminal"));
        Assert.Throws<AgyException>(() => profiles.Remove(cli, fx.Guard));
        Assert.Empty(started);
        Assert.True(Directory.Exists(CliData));
    }

    [Theory]
    [InlineData("app")]
    [InlineData("ide")]
    public void AChatGoesIntoTheCliAndBackAsItIs(string other)
    {
        var cli = Cli();
        var theirs = profiles.Get().Single(p => p.Id == other);

        var copied = AgyTransfer.Import(Bundle(theirs), cli, fx.Writer, fx.Guard);

        Assert.Equal("copied", copied.Status);
        Assert.Equal(Id, Assert.Single(AgyChats.List(cli)).ChatId);

        File.Delete(Path.Combine(theirs.DataDir, "conversations", Id + ".db"));
        var bundle = fx.At("back.zip");
        AgyTransfer.Export(Assert.Single(AgyChats.List(cli)), bundle, Options);

        Assert.Equal("copied", AgyTransfer.Import(bundle, theirs, fx.Writer, fx.Guard).Status);
        Assert.Equal(Id, Assert.Single(AgyChats.List(theirs)).ChatId);
    }

    [Fact]
    public void WhileAgyRunsAChatWithAFreeLockIsWritten()
    {
        var cli = Cli();
        var bundle = Bundle(profiles.Get().Single(p => p.Id == "app"));
        RunAgy();

        Assert.Equal("copied", AgyTransfer.Import(bundle, cli, fx.Writer, fx.Guard).Status);

        // there already, older, and nobody has it loaded: the lock file agy leaves behind is free
        File.SetLastWriteTimeUtc(Target, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        fx.Temp.Write($@"user\.gemini\antigravity-cli\presence\{Id}.lock", "");
        Assert.Equal("updated", AgyTransfer.Import(bundle, cli, fx.Writer, fx.Guard).Status);
    }

    [Theory]
    [InlineData("presence")]
    [InlineData("database")]
    public void AChatAgyHasOpenIsNotWrittenOver(string held)
    {
        var cli = Cli();
        var bundle = Bundle(profiles.Get().Single(p => p.Id == "app"));
        Assert.Equal("copied", AgyTransfer.Import(bundle, cli, fx.Writer, fx.Guard).Status);
        File.SetLastWriteTimeUtc(Target, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var lockFile = held == "database" ? Target : fx.Temp.Write($@"user\.gemini\antigravity-cli\presence\{Id}.lock", "");

        AgyImportResult refused;
        using (new FileStream(lockFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            refused = AgyTransfer.Import(bundle, cli, fx.Writer, fx.Guard);

        Assert.Equal(("close-first", "Close this conversation in agy first"), (refused.Status, refused.Reason));
        Assert.Equal(2020, File.GetLastWriteTimeUtc(Target).Year);
    }

    private string Target => Path.Combine(CliData, "conversations", Id + ".db");

    private sealed class Opens(List<string> started) : IAgySystem
    {
        public void Start(string exe, IReadOnlyList<string> args, IReadOnlyDictionary<string, string?> env, bool shell) => started.Add(exe);
        public bool ShowWindow(int processId) => false;
    }
}
