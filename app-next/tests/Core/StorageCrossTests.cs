using System.Diagnostics;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>An archive and its index row written by one app are read by the other (Windows PowerShell on temp folders).</summary>
public sealed class StorageCrossTests : IDisposable
{
    private readonly StorageFixture f = new();

    public void Dispose() => f.Dispose();

    private string PowerShell(string body)
    {
        var src = Path.Combine(Path.GetDirectoryName(TempFolder.AppFolder())!, "src");
        var script = f.In("cross.ps1");
        File.WriteAllText(script, "$ErrorActionPreference = 'Stop'\r\n" +
            $"foreach ($m in 'Storage.Guard','Storage.Scan','Storage.Archive') {{ . (Join-Path '{src}' \"$m.ps1\") }}\r\n" + body);
        var start = new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\"")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
        };
        // a PowerShell 7 parent leaves a module path that Windows PowerShell cannot load from
        start.Environment.Remove("PSModulePath");
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, error.Result);
        return output.Trim();
    }

    [Fact]
    public void ACoreArchiveIsReadByPowerShell()
    {
        var store = new LocalArchiveStore(f.Store, StorageFixture.Machine, () => f.Now);
        var archiver = new StorageArchiver(f.Roots, f.Probes, f.Work);
        var result = Assert.Single(archiver.Archive([f.Session()], store, StorageFixture.Machine, new StorageGuardOptions()));
        Assert.True(result.Ok, result.Reason);

        var output = PowerShell($"$rows = @(Get-StorageArchiveIndex -Target @{{ Kind = 'local'; Path = '{f.Store}' }})\r\n" +
            $"$read = Read-StorageArchive -ZipPath '{result.Path}'\r\n" +
            "'{0}|{1}|{2}|{3}' -f $rows.Count, $rows[0].key, $read.Verified, @($read.Manifest.parts).Count");

        Assert.Equal($"1|claude:{StorageFixture.Id}|True|3", output);
    }

    [Fact]
    public void APowerShellArchiveIsRestoredByCore()
    {
        var session = f.Session();
        var before = f.Files();
        var parts = string.Join(", ", session.Parts.Select(p => $"@{{ Role = '{p.Role}'; Path = '{p.Path}'; Kind = '{p.Kind}'; ProfileId = '{p.ProfileId}' }}"));
        var zip = PowerShell($"$s = [pscustomobject]@{{ Key = '{session.Key}'; Harness = 'claude'; Id = '{session.Id}'; Title = 'Fix'; Cwd = 'D:\\p'; LastActivity = $null; Bytes = 1\r\n" +
            $"  Parts = @({parts}); Profiles = @(@{{ Id = 'Work'; Name = 'Work' }}) }}\r\n" +
            "function New-StorageArchiveId { '20260101T000000000' }\r\n" +
            $"(New-StorageArchive -Session $s -OutDir '{f.Work}').ZipPath");
        File.Delete(f.Transcript);
        File.Delete(f.Meta);
        File.Delete(f.ToolFile);

        var result = Assert.Single(new StorageRestore(f.Roots, f.Probes)
            .Restore([new(session.Key, ZipPath: zip)], new LocalArchiveStore(f.Store, StorageFixture.Machine)));

        Assert.True(result.Ok, result.Reason);
        Assert.Equal(before, f.Files());
    }
}
