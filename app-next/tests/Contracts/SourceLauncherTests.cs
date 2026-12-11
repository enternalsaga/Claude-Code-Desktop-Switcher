using System.Diagnostics;
using System.Text;
using Switcher.Tests.Core;

namespace Switcher.Tests.Contracts;

/// <summary>SessionManager.ps1's functions, dot-sourced in Windows PowerShell: nothing is built or started.</summary>
public sealed class SourceLauncherTests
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

    [Fact]
    public void A_build_is_current_only_when_no_source_is_newer()
    {
        Assert.Equal("False\nTrue\nTrue\nFalse", PowerShell("""
            $old = [datetime]'2026-01-01'; $built = [datetime]'2026-01-02'; $new = [datetime]'2026-01-03'
            Test-UpToDate $null @($old)
            Test-UpToDate $built @($old, $built)
            Test-UpToDate $built @()
            Test-UpToDate $built @($old, $new)
            """));
    }

    [Fact]
    public void Build_output_is_no_source()
    {
        using var temp = new TempFolder();
        temp.Write(@"a.cs", "");
        temp.Write(@"bin\out.dll", "");
        temp.Write(@"deep\obj\gen.cs", "");
        foreach (var file in Directory.GetFileSystemEntries(temp.Path, "*", SearchOption.AllDirectories))
            if (Directory.Exists(file)) Directory.SetLastWriteTimeUtc(file, new DateTime(2020, 1, 1));
            else File.SetLastWriteTimeUtc(file, new DateTime(file.EndsWith("a.cs") ? 2020 : 2030, 1, 1));
        Directory.SetLastWriteTimeUtc(temp.Path, new DateTime(2020, 1, 1));

        Assert.Equal("True", PowerShell($"Test-UpToDate ([datetime]'2025-01-01') (Get-SourceTimes '{temp.Path}')"));
    }

    // The whole hop, with the command line Windows makes from the registered '... -HandleLink "%1"' and a host that only writes
    // down what it got. The copy of the script has a current build, so nothing is built; its log would go to the temp folder.
    private sealed class FakeInstall : IDisposable
    {
        private readonly TempFolder temp = new();
        private const string Output = @"host\bin\Release\net10.0-windows10.0.19041.0";

        public FakeInstall()
        {
            File.Copy(Path.Combine(TempFolder.AppFolder(), "SessionManager.ps1"), Path.Combine(temp.Path, "SessionManager.ps1"));
            foreach (var folder in new[] { "host", "core", @"ui\src", @"ui\dist", Output })
                Directory.CreateDirectory(Path.Combine(temp.Path, folder));
            temp.Write(@"ui\dist\index.html", "");
            PowerShell($$"""
                Add-Type -OutputType ConsoleApplication -OutputAssembly '{{Path.Combine(temp.Path, Output, "Switcher.Host.exe")}}' -TypeDefinition 'public static class P { public static int Main(string[] a) {
                    string d = System.AppDomain.CurrentDomain.BaseDirectory;
                    System.IO.File.WriteAllLines(d + "args.tmp", a); System.IO.File.Move(d + "args.tmp", d + "args.txt"); return 7; } }'
                """);
            File.SetLastWriteTimeUtc(temp.Write(@"host\bin\Release\built.stamp", ""), DateTime.UtcNow.AddHours(1));
        }

        /// <summary>The script's exit code and what the host got.</summary>
        public (int Exit, string[] Args) Run(string arguments)
        {
            var got = Path.Combine(temp.Path, Output, "args.txt");
            File.Delete(got);
            var start = new ProcessStartInfo("powershell.exe",
                $"-NoProfile -ExecutionPolicy Bypass -File \"{Path.Combine(temp.Path, "SessionManager.ps1")}\" {arguments}")
            { UseShellExecute = false, CreateNoWindow = true };
            start.Environment["LOCALAPPDATA"] = temp.Path;
            using var process = Process.Start(start)!;
            if (!process.WaitForExit(60_000)) { process.Kill(entireProcessTree: true); Assert.Fail("The script did not end."); }
            // without -Wait the host may still be writing
            string[] args = [];
            Assert.True(SpinWait.SpinUntil(() => TryRead(got, out args), 20_000), "The host was not started.");
            return (process.ExitCode, args);
        }

        // there is not yet readable: the host's rename shows the file while it still has it open
        private static bool TryRead(string file, out string[] lines)
        {
            lines = [];
            try { lines = File.ReadAllLines(file); return true; }
            catch (IOException) { return false; }
        }

        public void Dispose() => temp.Dispose();
    }

    [Fact]
    public void A_link_reaches_the_host_through_the_script_as_Windows_gave_it()
    {
        using var install = new FakeInstall();
        const string link = "claude://login/magic?code=a%20b&x=$(whoami);y='1'|z#frag";
        Assert.Equal(["-HandleLink", link], install.Run($"-HandleLink \"{link}\"").Args);
        // a quote splits the link into more arguments: the host must see them all, and refuses
        foreach (var crafted in new[] { "claude://x\" -Launch \"Work", "claude://x\" -Wait \"" })
            Assert.False(HostOptions.IsHandleLinkAlone(install.Run($"-HandleLink \"{crafted}\"").Args));
    }

    [Fact]
    public void The_script_waits_for_the_host_only_with_Wait()
    {
        using var install = new FakeInstall();
        var (exit, args) = install.Run("-Tray");
        Assert.Equal(0, exit);
        Assert.Equal(["-Tray"], args);

        (exit, args) = install.Run("-Wait -Launch \"Account 2\"");
        Assert.Equal(7, exit);
        Assert.Equal(["-Launch", "Account 2"], args);
    }

    [Theory]
    [InlineData(@"host\Program.cs")]
    [InlineData(@"core\deep\A.cs")]
    [InlineData(@"ui\src\app.tsx")]
    [InlineData(@"ui\index.html")]
    [InlineData(@"ui\vite.config.ts")]
    [InlineData(@"ui\package.json")]
    [InlineData(@"ui\tsconfig.json")]
    [InlineData("Directory.Build.targets")]
    public void A_newer_file_that_goes_into_the_build_makes_it_stale(string changed)
    {
        using var temp = new TempFolder();
        foreach (var folder in new[] { "host", "core", @"ui\src" }) Directory.CreateDirectory(Path.Combine(temp.Path, folder));
        File.SetLastWriteTimeUtc(temp.Write(changed, ""), new DateTime(2040, 1, 1));

        Assert.Equal("False", PowerShell($"Test-UpToDate ([datetime]'2035-01-01') (Get-BuildTimes '{temp.Path}')"));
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
}
