using System.Diagnostics;
using System.Text;
using Switcher.Tests.Core;

namespace Switcher.Tests.Contracts;

/// <summary>
/// SessionManager.ps1 in a temp copy of an install, with stub npm and dotnet first on PATH and a fake host: nothing real is built, and
/// the real Switcher.Host.exe is never started (it would hand over to a running app).
/// </summary>
public sealed class SourceLauncherTests : IClassFixture<SourceLauncherTests.FakeHostFolder>
{
    private static string PowerShell(string commands)
    {
        var script = Path.Combine(TempFolder.AppFolder(), "SessionManager.ps1");
        var code = $"$ProgressPreference = 'SilentlyContinue'; . '{script}'\n{commands}";
        var start = new ProcessStartInfo("powershell.exe",
            $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {Convert.ToBase64String(Encoding.Unicode.GetBytes(code))}")
        { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return output.Replace("\r", "").TrimEnd('\n');
    }

    // what Windows reads back from the line must be the arguments the script got: a quote in a link may not add one
    [Fact]
    public void An_argument_stays_one_argument()
    {
        Assert.Equal("\"-Tray\"\n\"a b\"\n\"x\\\" -Launch \\\"y\"\n\"end\\\\\"\n\"\"", PowerShell("""
            Format-Argument '-Tray'
            Format-Argument 'a b'
            Format-Argument 'x" -Launch "y'
            Format-Argument 'end\'
            Format-Argument ''
            """));
    }

    // a host that writes down what it got and ends with 7; with -Hold it stays until it is killed
    private static readonly Lazy<string> FakeHost = new(() =>
    {
        var exe = Path.Combine(Directory.CreateTempSubdirectory("switcher-fakehost-").FullName, "Switcher.Host.exe");
        PowerShell($$"""
            Add-Type -OutputType ConsoleApplication -OutputAssembly '{{exe}}' -TypeDefinition 'public static class P { public static int Main(string[] a) {
                string d = System.AppDomain.CurrentDomain.BaseDirectory;
                System.IO.File.WriteAllLines(d + "args.tmp", a); System.IO.File.Move(d + "args.tmp", d + "args.txt");
                if (System.Array.IndexOf(a, "-Hold") >= 0) System.Threading.Thread.Sleep(System.Threading.Timeout.Infinite);
                return 7; } }'
            """);
        return exe;
    });

    /// <summary>The fake host's folder goes when the tests of this class are done.</summary>
    public sealed class FakeHostFolder : IDisposable
    {
        public void Dispose()
        {
            if (!FakeHost.IsValueCreated) return;
            try { Directory.Delete(Path.GetDirectoryName(FakeHost.Value)!, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private const string Output = @"host\bin\Release\net10.0-windows10.0.19041.0";

    // the stubs take the folder after --outDir (npm) or -o (dotnet) and put a file there that says which build made it
    private static string Stub(string tool, string flag, string failing, string body) =>
        string.Join("\r\n", "@echo off", $"echo {tool} %*>>\"%STUB_LOG%\"",
            $"if defined {failing} (echo {tool} boom 1>&2 & exit /b 1)",
            $"set \"FLAG={flag}\"", "set out=", ":next", "if \"%~1\"==\"\" goto done", "if \"%~1\"==\"%FLAG%\" set \"out=%~2\"", "shift", "goto next", ":done",
            "if not defined out exit /b 0", "mkdir \"%out%\" 2>nul", body, "exit /b 0", "");

    private sealed record Run(int Exit, string Out, string Error, string[] Args);

    // An install of the app folder: the sources, a usable build ("old") and the script with its stubs.
    private sealed class FakeInstall : IDisposable
    {
        public readonly TempFolder Temp = new();
        private readonly List<Process> held = [];

        public FakeInstall(bool exe = true, bool page = true, bool stamp = true, bool folders = true)
        {
            File.Copy(Path.Combine(TempFolder.AppFolder(), "SessionManager.ps1"), Path.Combine(Temp.Path, "SessionManager.ps1"));
            File.Copy(Path.Combine(TempFolder.AppFolder(), "SessionManager.bat"), Path.Combine(Temp.Path, "SessionManager.bat"));
            Temp.Write("env.ps1", "");
            foreach (var folder in new[] { "host", "core", @"ui\src" }) Directory.CreateDirectory(Path.Combine(Temp.Path, folder));
            Temp.Write(@"host\Switcher.Host.csproj", "");
            Temp.Write(@"ui\package-lock.json", "");
            if (folders) foreach (var folder in new[] { Output, @"host\obj", @"core\obj" }) Directory.CreateDirectory(Path.Combine(Temp.Path, folder));
            if (exe) { File.Copy(FakeHost.Value, Path.Combine(Temp.Path, Output, "Switcher.Host.exe")); Temp.Write(Output + @"\marker.txt", "old"); }
            if (page) Temp.Write(@"ui\dist\index.html", "old");
            if (stamp) File.SetLastWriteTimeUtc(Temp.Write(@"host\bin\Release\built.stamp", ""), new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));
            Temp.Write(@"stubs\npm.cmd", Stub("npm", "--outDir", "STUB_NPM_FAIL", "echo %STUB_ID%>\"%out%\\index.html\""));
            Temp.Write(@"stubs\dotnet.cmd", Stub("dotnet", "-o", "STUB_DOTNET_FAIL",
                "copy /y \"%FAKE_HOST%\" \"%out%\\Switcher.Host.exe\" >nul\r\necho %STUB_ID%>\"%out%\\marker.txt\""));
        }

        public string At(string relative) => System.IO.Path.Combine(Temp.Path, relative);
        public string Stamp => At(@"host\bin\Release\built.stamp");
        public string Marker => File.Exists(At(Output + @"\marker.txt")) ? File.ReadAllText(At(Output + @"\marker.txt")).Trim() : "";
        public string Page => File.Exists(At(@"ui\dist\index.html")) ? File.ReadAllText(At(@"ui\dist\index.html")).Trim() : "";
        public string[] Builds => File.Exists(At("stub.log")) ? File.ReadAllLines(At("stub.log")) : [];

        /// <summary>A fake host that stays, started from this folder: the app is running here.</summary>
        public Process Hold()
        {
            var process = Process.Start(new ProcessStartInfo(At(Output + @"\Switcher.Host.exe"), "-Hold") { UseShellExecute = false, CreateNoWindow = true })!;
            held.Add(process);
            SpinWait.SpinUntil(() => File.Exists(At(Output + @"\args.txt")), 20_000);
            return process;
        }

        /// <summary>The script's end, and what the host got (nothing when it was not started).</summary>
        public Run Start(string arguments, Action<ProcessStartInfo>? setup = null, string file = "SessionManager.ps1", bool hostStarts = true)
        {
            var got = At(Output + @"\args.txt");
            if (File.Exists(got)) File.Delete(got);
            var command = file.EndsWith(".bat") ? new ProcessStartInfo("cmd.exe", $"/c \"\"{At(file)}\" {arguments}\"")
                : new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{At(file)}\" {arguments}");
            command.UseShellExecute = false;
            command.CreateNoWindow = true;
            command.RedirectStandardOutput = command.RedirectStandardError = true;
            command.Environment["LOCALAPPDATA"] = Temp.Path;
            command.Environment["PATH"] = At("stubs") + ";" + Environment.GetEnvironmentVariable("PATH");
            command.Environment["STUB_LOG"] = At("stub.log");
            command.Environment["FAKE_HOST"] = FakeHost.Value;
            command.Environment["STUB_ID"] = "new";
            setup?.Invoke(command);
            using var process = Process.Start(command)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(120_000)) { process.Kill(entireProcessTree: true); Assert.Fail("The script did not end (a message box?)."); }
            // without -Wait the host may still be writing
            string[] args = [];
            if (hostStarts) Assert.True(SpinWait.SpinUntil(() => TryRead(got, out args), 20_000), "The host was not started.");
            else Assert.False(File.Exists(got), "The host was started.");
            return new Run(process.ExitCode, output.Result, error.Result, args);
        }

        // there is not yet readable: the host's rename shows the file while it still has it open
        private static bool TryRead(string file, out string[] lines)
        {
            lines = [];
            try { lines = File.ReadAllLines(file); return true; }
            catch (IOException) { return false; }
        }

        public void Dispose()
        {
            foreach (var process in held) { try { if (!process.HasExited) process.Kill(); process.WaitForExit(); } catch (InvalidOperationException) { } }
            Temp.Dispose();
        }
    }

    // The whole hop, with the command line Windows makes from the registered '... -HandleLink "%1"' and a host that only writes
    // down what it got. The copy of the script has a usable build, so nothing is built.
    [Fact]
    public void A_link_reaches_the_host_through_the_script_as_Windows_gave_it()
    {
        using var install = new FakeInstall();
        const string link = "claude://login/magic?code=a%20b&x=$(whoami);y='1'|z#frag";
        Assert.Equal(["-HandleLink", link], install.Start($"-HandleLink \"{link}\"").Args);
        // a quote splits the link into more arguments: the host must see them all, and refuses
        foreach (var crafted in new[] { "claude://x\" -Launch \"Work", "claude://x\" -Wait \"", "claude://x\" -Build \"" })
            Assert.False(HostOptions.IsHandleLinkAlone(install.Start($"-HandleLink \"{crafted}\"").Args));
        Assert.Empty(install.Builds);
    }

    [Fact]
    public void Build_beside_a_link_goes_to_the_host_and_builds_nothing()
    {
        using var install = new FakeInstall();
        var run = install.Start("-HandleLink \"x\" -Build");

        Assert.Equal(["-HandleLink", "x", "-Build"], run.Args);
        Assert.Empty(install.Builds);
    }

    [Fact]
    public void The_script_waits_for_the_host_only_with_Wait()
    {
        using var install = new FakeInstall();
        var run = install.Start("-Tray");
        Assert.Equal(0, run.Exit);
        Assert.Equal(["-Tray"], run.Args);

        run = install.Start("-Wait -Launch \"Account 2\"");
        Assert.Equal(7, run.Exit);
        Assert.Equal(["-Launch", "Account 2"], run.Args);
    }

    [Fact]
    public void A_start_with_a_newer_source_opens_the_old_build_and_builds_nothing()
    {
        using var install = new FakeInstall();
        File.SetLastWriteTimeUtc(install.Temp.Write(@"host\Program.cs", ""), DateTime.UtcNow.AddDays(1));

        Assert.Equal(["-Tray"], install.Start("-Tray").Args);
        Assert.Empty(install.Builds);
        Assert.Equal(("old", "old"), (install.Marker, install.Page));
    }

    [Theory]
    [InlineData("exe")]
    [InlineData("page")]
    [InlineData("stamp")]
    public void A_start_with_no_usable_build_builds_once_and_then_opens_it(string missing)
    {
        using var install = new FakeInstall(exe: missing != "exe", page: missing != "page", stamp: missing != "stamp");

        var run = install.Start("-Tray");

        Assert.Equal(["-Tray"], run.Args);
        Assert.Single(install.Builds, line => line.StartsWith("dotnet build", StringComparison.Ordinal));
        Assert.Single(install.Builds, line => line.StartsWith("npm run build", StringComparison.Ordinal));
        Assert.Equal(("new", "new"), (install.Marker, install.Page));
        Assert.True(File.Exists(install.Stamp));
    }

    [Fact]
    public void Build_builds_both_parts_swaps_them_in_and_starts_no_host()
    {
        using var install = new FakeInstall();
        var before = DateTime.UtcNow.AddSeconds(-1);

        var run = install.Start("-Build -Tray", hostStarts: false);

        Assert.Equal(0, run.Exit);
        Assert.Equal(("new", "new"), (install.Marker, install.Page));
        Assert.True(File.GetLastWriteTimeUtc(install.Stamp) > before);
        // the exe is where it was, and nothing of the staging is left
        Assert.True(File.Exists(install.At(Output + @"\Switcher.Host.exe")));
        Assert.False(Directory.Exists(install.At(@"host\bin\staging")));
        // the page is built into staging, not into ui\dist
        var page = Assert.Single(install.Builds, line => line.StartsWith("npm run build", StringComparison.Ordinal));
        Assert.Contains(@"host\bin\staging\dist", page);
    }

    [Fact]
    public void Build_again_swaps_over_the_build_it_made()
    {
        using var install = new FakeInstall();
        install.Start("-Build", hostStarts: false);

        var run = install.Start("-Build", s => s.Environment["STUB_ID"] = "newer", hostStarts: false);

        Assert.Equal(0, run.Exit);
        Assert.Equal(("newer", "newer"), (install.Marker, install.Page));
    }

    [Theory]
    [InlineData("STUB_DOTNET_FAIL", "dotnet boom")]
    [InlineData("STUB_NPM_FAIL", "npm boom")]
    public void A_failing_Build_says_so_on_stderr_and_leaves_the_old_build(string failing, string message)
    {
        using var install = new FakeInstall();
        var stamp = File.GetLastWriteTimeUtc(install.Stamp);

        // a message box would hang: Start ends the run after two minutes and fails
        var run = install.Start("-Build", s => s.Environment[failing] = "1", hostStarts: false);

        Assert.Equal(1, run.Exit);
        Assert.Contains(message, run.Error);
        Assert.Equal(("old", "old", stamp), (install.Marker, install.Page, File.GetLastWriteTimeUtc(install.Stamp)));
    }

    [Fact]
    public void Build_refuses_while_the_app_runs_from_the_folder()
    {
        using var install = new FakeInstall();
        var stamp = File.GetLastWriteTimeUtc(install.Stamp);
        var app = install.Hold();

        var run = install.Start("-Build", hostStarts: false);

        Assert.Equal(1, run.Exit);
        Assert.Contains("running", run.Error);
        Assert.Empty(install.Builds);
        Assert.False(app.HasExited);
        Assert.Equal(("old", "old", stamp), (install.Marker, install.Page, File.GetLastWriteTimeUtc(install.Stamp)));
    }

    [Fact]
    public void A_swap_that_fails_at_the_page_puts_the_old_build_back()
    {
        using var install = new FakeInstall();
        var stamp = File.GetLastWriteTimeUtc(install.Stamp);
        // an open file keeps its folder from being moved
        var open = new FileStream(install.At(@"ui\dist\index.html"), FileMode.Open, FileAccess.Read, FileShare.None);

        Run run;
        try { run = install.Start("-Build", hostStarts: false); }
        finally { open.Dispose(); }

        Assert.Equal(1, run.Exit);
        Assert.Equal(("old", "old", stamp), (install.Marker, install.Page, File.GetLastWriteTimeUtc(install.Stamp)));
        Assert.True(File.Exists(install.At(Output + @"\Switcher.Host.exe")));
    }

    // what an earlier build left in host\bin\replaced and could not delete (antivirus, Explorer): the build must not move the
    // build that runs into it, and a failed swap must not put that leftover back as the build
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_leftover_that_cannot_be_deleted_stops_the_build_and_the_old_build_stays(bool pageHeld)
    {
        using var install = new FakeInstall();
        var stamp = File.GetLastWriteTimeUtc(install.Stamp);
        install.Temp.Write(@"host\bin\replaced\host\held.txt", "leftover");
        using var leftover = new FileStream(install.At(@"host\bin\replaced\host\held.txt"), FileMode.Open, FileAccess.Read, FileShare.None);
        using var page = pageHeld ? new FileStream(install.At(@"ui\dist\index.html"), FileMode.Open, FileAccess.Read, FileShare.None) : null;

        var run = install.Start("-Build", hostStarts: false);

        Assert.Equal(1, run.Exit);
        Assert.Contains("replaced", run.Error);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(install.Stamp));
        page?.Dispose();
        leftover.Dispose();
        Assert.Equal(("old", "old"), (install.Marker, install.Page));
        Assert.True(File.Exists(install.At(Output + @"\Switcher.Host.exe")));
    }

    [Fact]
    public void A_first_build_in_a_folder_without_bin_and_obj_is_not_unbuilt_afterwards()
    {
        using var install = new FakeInstall(exe: false, page: false, stamp: false, folders: false);

        Assert.Equal(0, install.Start("-Build", hostStarts: false).Exit);

        Assert.False(BuildFreshness.IsStale(install.Temp.Path, install.Stamp));
    }

    [Fact]
    public void The_batch_file_returns_the_exit_code_of_Build_in_its_own_console()
    {
        using var install = new FakeInstall();

        Assert.Equal(0, install.Start("-Build", file: "SessionManager.bat", hostStarts: false).Exit);
        var run = install.Start("-Build", s => s.Environment["STUB_DOTNET_FAIL"] = "1", file: "SessionManager.bat", hostStarts: false);
        Assert.Equal(1, run.Exit);
        Assert.Contains("dotnet boom", run.Error);
    }
}
