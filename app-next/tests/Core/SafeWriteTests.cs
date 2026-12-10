using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>The cases of tests\SafeWrite.Tests.ps1. Everything happens under %TEMP%.</summary>
public sealed class SafeWriteTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly string _home;
    private readonly string _work;
    private readonly SafeWriter _writer;

    public SafeWriteTests()
    {
        _home = Path.Combine(_temp.Path, "home");
        _work = Directory.CreateDirectory(Path.Combine(_temp.Path, "work")).FullName;
        _writer = new SafeWriter(_home);
    }

    public void Dispose() => _temp.Dispose();

    private string Work(string name) => Path.Combine(_work, name);
    private string Index => Path.Combine(_home, "backups", "index.jsonl");

    private List<(string Original, string Backup, string Op)> Lines() => !File.Exists(Index) ? [] : File.ReadAllLines(Index).Where(l => l.Length > 0)
        .Select(l => JsonDocument.Parse(l).RootElement)
        .Select(e => (e.GetProperty("original").GetString()!, e.GetProperty("backup").GetString()!, e.GetProperty("op").GetString()!)).ToList();

    private string[] Backups() => !Directory.Exists(Path.Combine(_home, "backups")) ? []
        : Directory.GetFiles(Path.Combine(_home, "backups"), "*", SearchOption.AllDirectories).Where(f => !f.EndsWith("index.jsonl", StringComparison.Ordinal)).ToArray();

    private void NoTempLeft() => Assert.Empty(Directory.GetFiles(_work, "*.tmp-*", SearchOption.AllDirectories));

    [Fact]
    public void CreateReplaceWithBackupAndUnchanged()
    {
        var a = Work("a.txt");
        Assert.Equal("created", _writer.WriteText(a, "one", op: "test"));
        Assert.Equal((byte)'o', File.ReadAllBytes(a)[0]);
        Assert.Empty(Backups());

        Assert.Equal("replaced", _writer.WriteText(a, "two", op: "test"));
        var backup = Assert.Single(Backups());
        Assert.Equal("one", File.ReadAllText(backup));
        var line = Assert.Single(Lines());
        Assert.Equal((a, backup, "test"), line);

        Assert.Equal("unchanged", _writer.WriteText(a, "two", op: "test"));
        Assert.Single(Backups());

        var source = Work("src.bin");
        File.WriteAllBytes(source, [1, 2, 3, 255]);
        var c = Work(@"sub\c.bin");
        Assert.Equal("created", _writer.CopyFrom(c, source));
        Assert.Equal(SafeWriter.Sha256(source), SafeWriter.Sha256(c));
        Assert.Equal("replaced", _writer.WriteBytes(c, [9, 9]));
        Assert.Equal(2, new FileInfo(c).Length);
        NoTempLeft();
    }

    [Fact]
    public void AFailedVerifyOrALockedTargetLeavesTheOldFile()
    {
        var v = Work("v.txt");
        _writer.WriteText(v, "old");
        var ex = Assert.Throws<IOException>(() => _writer.WriteText(v, "new", verify: (_, _) => false));
        Assert.StartsWith("write-verify-failed:", ex.Message);
        Assert.Equal("old", File.ReadAllText(v));
        Assert.Empty(Backups());
        Assert.Throws<IOException>(() => _writer.WriteText(Work("n.txt"), "x", verify: (_, _) => false));
        Assert.False(File.Exists(Work("n.txt")));

        using (new FileStream(v, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.ThrowsAny<IOException>(() => _writer.WriteText(v, "locked-new"));
        Assert.Equal("old", File.ReadAllText(v));
        Assert.Empty(Backups());
        NoTempLeft();
    }

    [Fact]
    public void UndoTakesTheTransactionBack()
    {
        var r = Work("r1.txt");
        _writer.WriteText(r, "r1-old");
        var txn = _writer.Begin("txn-test");
        _writer.WriteText(Work("new1.txt"), "n1", txn);
        _writer.WriteText(Work(@"deep\er\new2.txt"), "n2", txn);
        _writer.WriteText(r, "r1-new", txn);
        Assert.Equal(2, txn.Created.Count);
        Assert.Single(txn.Backups);

        Assert.Empty(_writer.Undo(txn));
        Assert.False(File.Exists(Work("new1.txt")));
        Assert.False(Directory.Exists(Work("deep")));
        Assert.Equal("r1-old", File.ReadAllText(r));
        Assert.True(txn.Done);

        var ok = _writer.Begin("txn-ok");
        _writer.WriteText(r, "r1-kept", ok);
        _writer.Complete(ok);
        Assert.Equal("r1-kept", File.ReadAllText(r));
        Assert.True(ok.Done);
    }

    [Fact]
    public void RetentionByCountHeldAgeAndSize()
    {
        var r = Work("ret.txt");
        for (var i = 1; i <= 8; i++) { _writer.WriteText(r, $"v{i}", op: "ret"); Thread.Sleep(15); }
        Assert.Equal(5, Lines().Count);
        Assert.Equal(5, Backups().Length);
        Assert.Equal("v7", File.ReadAllText(Lines()[^1].Backup));

        var oldest = Lines()[0].Backup;
        _writer.Retain(maxPerPath: 1, held: [oldest]);
        Assert.Equal(2, Lines().Count);
        Assert.True(File.Exists(oldest));
        _writer.Retain(now: DateTime.UtcNow.AddDays(8));
        Assert.Empty(Backups());
        Assert.Empty(Lines());

        var txn = _writer.Begin("held");
        _writer.WriteText(r, "held-1", txn);
        _writer.Retain(now: DateTime.UtcNow.AddDays(30));
        Assert.True(File.Exists(txn.Backups[0].Backup));
        _writer.Complete(txn);
        _writer.Retain(maxBytes: 1);
        Assert.Empty(Backups());
    }

    [Fact]
    public void BookkeepingNeverFailsAGoodWrite()
    {
        var logged = new List<string>();
        var writer = new SafeWriter(_home, logged.Add);
        var f = Work("late.txt");
        writer.WriteText(f, "v1");
        // index.jsonl is a folder, so the line cannot be written
        Directory.CreateDirectory(Index);
        Assert.Equal("replaced", writer.WriteText(f, "v2"));
        var txn = writer.Begin("late-txn");
        Assert.Equal("replaced", writer.WriteText(f, "v3", txn));
        writer.Undo(txn);
        Assert.Equal("v2", File.ReadAllText(f));
        Assert.NotEmpty(logged);
        Directory.Delete(Index, true);

        // a date that cannot be read makes retention throw
        var json = JsonText.Quote(f);
        File.WriteAllText(Index, $"{{\"at\":\"not a date\",\"op\":\"x\",\"original\":\"C:\\\\x\",\"backup\":{json},\"sha256\":\"0\"}}\n");
        Assert.Equal("replaced", writer.WriteText(f, "v4"));
        Assert.Equal("v4", File.ReadAllText(f));

        var old = Work("olddate.bak");
        File.WriteAllText(old, "old");
        File.WriteAllText(Index, $"{{\"at\":\"\\/Date(1700000000000)\\/\",\"op\":\"x\",\"original\":\"C:\\\\y\",\"backup\":{JsonText.Quote(old)},\"sha256\":\"0\"}}\n");
        writer.Retain();
        Assert.False(File.Exists(old));
    }

    [Fact]
    public void TheIndexLineIsTheOnePowerShellWrites()
    {
        var file = Work("Đề án's.json");
        _writer.WriteText(file, "one", op: "golden");
        _writer.WriteText(file, "two", op: "golden");
        var line = File.ReadAllText(Index).TrimEnd('\n').Replace(JsonText.Quote(_temp.Path)[1..^1], "~");
        line = Regex.Replace(line, "\"at\":\"[^\"]+\"", "\"at\":\"<at>\"");
        line = Regex.Replace(line, @"\d{8}(?=\\\\golden-)", "<day>");
        line = Regex.Replace(line, @"(?<=golden-)\d{9}", "<time>");
        ParityAssert.Golden("Foundations", "index", new[] { line });
    }

    // ---- both apps work on the same backups folder --------------------------------------------------------------------------

    private void PowerShell(string script)
    {
        var module = Path.Combine(TempFolder.AppFolder(), "..", "src", "Harness.SafeWrite.ps1");
        var file = _temp.Write("cross.ps1", "$ErrorActionPreference = 'Stop'\n. $env:SW_MODULE\n$script:SwitcherHome = $env:SW_HOME\n" + script);
        var start = new ProcessStartInfo("powershell.exe", ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", file])
        {
            RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
        };
        start.Environment["SW_MODULE"] = Path.GetFullPath(module);
        start.Environment["SW_HOME"] = _home;
        start.Environment["SW_FILE"] = Work("Đề án.txt");
        // inherited from a PowerShell 7 parent it would hide Windows PowerShell's own modules
        start.Environment.Remove("PSModulePath");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, error + output.Result);
    }

    [Fact]
    public void CoreRunsRetentionOnAnIndexPowerShellWrote()
    {
        PowerShell("1..4 | ForEach-Object { [void](Write-FileSafe -Path $env:SW_FILE -Text \"v$_\" -Op 'cross'); Start-Sleep -Milliseconds 20 }");
        Assert.Equal(3, Lines().Count);
        _writer.Retain(maxPerPath: 1);
        var line = Assert.Single(Lines());
        Assert.Equal(Work("Đề án.txt"), line.Original);
        Assert.Equal("v3", File.ReadAllText(line.Backup));
        Assert.Single(Backups());
    }

    [Fact]
    public void PowerShellRunsRetentionOnAnIndexCoreWrote()
    {
        for (var i = 1; i <= 4; i++) { _writer.WriteText(Work("Đề án.txt"), $"v{i}", op: "cross"); Thread.Sleep(20); }
        Assert.Equal(3, Lines().Count);
        PowerShell("Invoke-SafeWriteRetention -MaxPerPath 1");
        var line = Assert.Single(Lines());
        Assert.Equal(Work("Đề án.txt"), line.Original);
        Assert.Equal("v3", File.ReadAllText(line.Backup));
        Assert.Single(Backups());
    }
}
