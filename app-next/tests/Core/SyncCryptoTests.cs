using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Switcher.Core;

namespace Switcher.Tests.Core;

/// <summary>All passphrases and keys here are made up. Temp files only.</summary>
public sealed class SyncCryptoTests : IDisposable
{
    private const string FakePass = "test-only fake passphrase";
    private const string Salt = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";
    private const string ExpectedKey = "4024b1c76bb70a5216a1a81b6015f0ff85288c68b3b4a25a3730d04b171da204914a9d3cfa5776e73d3825a8e66370b7ca4f9e3d3932f88cd31911fd715cb4cd";
    private const string Check = "2d68b4b33ad19a5ba9f6773e095bbdc0d849f1fd657d22869a57598a040ffcec";

    private static readonly SyncKdf Kdf = new(Salt, 1000, Check);
    private static readonly byte[] Key = Convert.FromHexString(ExpectedKey);
    private readonly TempFolder tmp = new();

    public void Dispose() => tmp.Dispose();

    private string At(string name) => Path.Combine(tmp.Path, name);

    private static string Reason(Action act) => Assert.Throws<SyncException>(act).Message;

    [Fact]
    public void The_key_matches_the_independent_vector()
    {
        Assert.Equal(Key, SyncCrypto.GetKey(FakePass, Kdf));
        Assert.Equal("wrong-passphrase", Reason(() => SyncCrypto.GetKey("another fake passphrase", Kdf)));
        Reason(() => SyncCrypto.GetKey("", Kdf));
        Reason(() => SyncCrypto.GetKey(FakePass, Kdf with { Iterations = 999_999_999 }));
        Reason(() => SyncCrypto.GetKey(FakePass, Kdf with { Salt = "AAAA" }));
        var made = SyncCrypto.NewKdf(FakePass, 1000);
        Assert.Equal(made.KeyCheck, SyncCrypto.KeyCheck(SyncCrypto.GetKey(FakePass, made)));
        Assert.NotEqual(made.Salt, SyncCrypto.NewKdf(FakePass, 1000).Salt);
    }

    [Fact]
    public void Files_round_trip_and_a_changed_file_writes_nothing()
    {
        foreach (var size in new[] { 0, 1, 15, 16, 17, 200_000 })
        {
            var bytes = Enumerable.Range(0, size).Select(i => (byte)(i * 31)).ToArray();
            File.WriteAllBytes(At("in"), bytes);
            SyncCrypto.EncryptFile(At("in"), At($"e{size}"), Key);
            Assert.Equal(21 + (size / 16 + 1) * 16 + 32, new FileInfo(At($"e{size}")).Length);
            SyncCrypto.DecryptFile(At($"e{size}"), At("out"), Key);
            Assert.Equal(bytes, File.ReadAllBytes(At("out")));
        }

        var good = File.ReadAllBytes(At("e17"));
        var bad = new List<byte[]>();
        foreach (var spot in new[] { 1, 4, 10, 30, good.Length - 3 })
        {
            var copy = good.ToArray();
            copy[spot] ^= 1;
            bad.Add(copy);
        }
        bad.AddRange(new[] { 0, 10, 52, 53, good.Length - 1 }.Select(n => good[..n]));
        foreach (var file in bad)
        {
            File.WriteAllBytes(At("bad"), file);
            Assert.Equal("mac-mismatch", Reason(() => SyncCrypto.DecryptFile(At("bad"), At("none"), Key)));
        }
        var otherMacHalf = Key.ToArray();
        otherMacHalf[40] ^= 255;
        Assert.Equal("mac-mismatch", Reason(() => SyncCrypto.DecryptFile(At("e17"), At("none"), otherMacHalf)));
        File.WriteAllBytes(At("bad"), GoodMacBadPadding());
        Assert.Equal("mac-mismatch", Reason(() => SyncCrypto.DecryptFile(At("bad"), At("none"), Key)));
        Reason(() => SyncCrypto.EncryptFile(At("in"), At("none"), [1, 2, 3]));
        Assert.Throws<FileNotFoundException>(() => SyncCrypto.EncryptFile(At("missing"), At("none"), Key));
        Assert.False(File.Exists(At("none")));
        Assert.Empty(Directory.GetFiles(tmp.Path, "*.tmp-*"));
    }

    // The MAC passes and the padding does not, as with a wrong AES half. Made by hand: under a random IV a wrong AES half
    // leaves valid padding about once in 256 times.
    private static byte[] GoodMacBadPadding()
    {
        using var aes = Aes.Create();
        aes.Key = Key[..32];
        var iv = new byte[16];
        byte[] signed = [.. "HSE1"u8, 1, .. iv, .. aes.EncryptCbc(new byte[16], iv, PaddingMode.None)]; // ends in 0: no padding
        return [.. signed, .. HMACSHA256.HashData(Key.AsSpan(32), signed)];
    }

    [Fact]
    public void Strings_round_trip()
    {
        var title = "chat " + (char)0x0111 + (char)0x4E2D + char.ConvertFromUtf32(0x1F600);
        var enc = SyncCrypto.EncryptString(title, Key);
        Assert.Equal(title, SyncCrypto.DecryptString(enc, Key));
        Assert.Equal("", SyncCrypto.DecryptString(SyncCrypto.EncryptString("", Key), Key));
        Assert.NotEqual(enc, SyncCrypto.EncryptString(title, Key));
        Assert.Equal("mac-mismatch", Reason(() => SyncCrypto.DecryptString("not base64 !!", Key)));
    }

    [Fact]
    public void The_cached_key_is_protected_and_void_for_another_record()
    {
        var path = At("sync-key.bin");
        Assert.Null(SyncKeyCache.Get(Kdf, path));
        SyncKeyCache.Save(Key, Kdf, path);
        Assert.DoesNotContain(ExpectedKey[..32], Convert.ToHexStringLower(File.ReadAllBytes(path)));
        Assert.Equal(Key, SyncKeyCache.Get(Kdf, path));
        Assert.Null(SyncKeyCache.Get(Kdf with { Salt = Convert.ToBase64String(new byte[32]) }, path));
        Assert.Null(SyncKeyCache.Get(Kdf with { KeyCheck = new string('0', 64) }, path));
        File.WriteAllBytes(path, [1, 2, 3]);
        Assert.Null(SyncKeyCache.Get(Kdf, path));
    }

    // both ways: PowerShell reads what Core wrote, and Core reads what PowerShell wrote (the golden file)
    [Fact]
    public void Core_files_strings_and_key_cache_are_read_by_PowerShell()
    {
        File.WriteAllText(At("in"), "from core");
        SyncCrypto.EncryptFile(At("in"), At("core.enc"), Key);
        SyncKeyCache.Save(Key, Kdf, At("sync-key.bin"));
        var script = $". '{Path.Combine(TempFolder.AppFolder(), "..", "src", "Harness.Sync.Crypto.ps1")}'; " +
            $"$kdf = @{{ salt = '{Salt}'; iterations = 1000; keyCheck = '{Check}' }}; " +
            $"$key = Get-SyncKeyCache -Kdf $kdf -Path '{At("sync-key.bin")}'; " +
            $"Unprotect-SyncFile -In '{At("core.enc")}' -Out '{At("ps.txt")}' -Key $key; " +
            $"Unprotect-SyncString -Text '{SyncCrypto.EncryptString("title from core", Key)}' -Key $key";
        using var ps = Process.Start(new ProcessStartInfo("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", script])
            { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        var output = ps.StandardOutput.ReadToEnd().Trim();
        var error = ps.StandardError.ReadToEnd();
        ps.WaitForExit();

        Assert.Equal("", error);
        Assert.Equal("title from core", output);
        Assert.Equal("from core", File.ReadAllText(At("ps.txt")));
    }

    [Fact]
    public void Core_reads_what_PowerShell_encrypted()
    {
        var golden = JsonDocument.Parse(File.ReadAllText(Path.Combine(TempFolder.AppFolder(), "tests", "Golden", "Sync", "crypto.json"))).RootElement;
        Assert.Equal(Check, golden.GetProperty("keyCheck").GetString());
        var text = golden.GetProperty("text").GetString();
        Assert.Equal(text, SyncCrypto.DecryptString(golden.GetProperty("enc").GetString()!, Key));
    }
}
