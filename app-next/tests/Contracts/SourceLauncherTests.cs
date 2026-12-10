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
