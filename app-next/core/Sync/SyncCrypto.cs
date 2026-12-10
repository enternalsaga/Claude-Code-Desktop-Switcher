using System.Security.Cryptography;
using System.Text;

namespace Switcher.Core;

/// <summary>The message is the reason: wrong-passphrase, mac-mismatch, or what is wrong with the sync settings.</summary>
public sealed class SyncException(string message) : IOException(message);

/// <summary>The key-derivation record of sync.json.</summary>
public sealed record SyncKdf(string Salt, long Iterations, string KeyCheck);

/// <summary>
/// The passphrase key and the .enc format (Harness.Sync.Crypto.ps1):
/// key = PBKDF2-SHA256(passphrase, salt, iterations), 64 bytes: AES-256 key | HMAC key.
/// .enc = 'HSE1' | version 1 | iv (16) | AES-256-CBC PKCS7 | HMAC-SHA256 over every byte before it.
/// The MAC is checked before anything is decrypted or written. A passphrase or a key is never logged.
/// </summary>
public static class SyncCrypto
{
    public const int DefaultIterations = 600_000;
    private const int MaxIterations = 10_000_000, HeadSize = 21, MacSize = 32;
    private static readonly byte[] Magic = "HSE1"u8.ToArray();
    private const string KeyCheckLabel = "harness-sync-keycheck-v1";

    public static string KeyCheck(byte[] key)
    {
        AssertKey(key);
        return Convert.ToHexStringLower(HMACSHA256.HashData(key.AsSpan(32), Encoding.ASCII.GetBytes(KeyCheckLabel)));
    }

    /// <summary>Iterations is only lowered by tests.</summary>
    public static SyncKdf NewKdf(string passphrase, int iterations = DefaultIterations)
    {
        var salt = RandomNumberGenerator.GetBytes(32);
        return new SyncKdf(Convert.ToBase64String(salt), iterations, KeyCheck(Derive(passphrase, salt, iterations)));
    }

    /// <summary>The 64-byte key; throws wrong-passphrase when it does not match the record.</summary>
    public static byte[] GetKey(string passphrase, SyncKdf kdf)
    {
        var key = Derive(passphrase, Salt(kdf), (int)kdf.Iterations);
        return Matches(key, kdf) ? key : throw new SyncException("wrong-passphrase");
    }

    internal static bool Matches(byte[] key, SyncKdf kdf) => CryptographicOperations.FixedTimeEquals(
        Encoding.ASCII.GetBytes(KeyCheck(key)), Encoding.ASCII.GetBytes((kdf.KeyCheck ?? "").ToLowerInvariant()));

    // the salt of a record whose values are usable
    internal static byte[] Salt(SyncKdf kdf)
    {
        var salt = new byte[48];
        if (!Convert.TryFromBase64String(kdf.Salt ?? "", salt, out var length) || length != 32) throw new SyncException("The sync settings hold an invalid salt.");
        if (kdf.Iterations is < 1 or > MaxIterations) throw new SyncException("The sync settings hold an invalid iteration count.");
        return salt[..32];
    }

    private static byte[] Derive(string passphrase, byte[] salt, int iterations)
    {
        if (string.IsNullOrEmpty(passphrase)) throw new SyncException("The passphrase is empty.");
        var bytes = Encoding.UTF8.GetBytes(passphrase);
        try { return Rfc2898DeriveBytes.Pbkdf2(bytes, salt, iterations, HashAlgorithmName.SHA256, 64); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal static void AssertKey(byte[] key)
    {
        if (key is not { Length: 64 }) throw new SyncException("The sync key must be 64 bytes.");
    }

    /// <summary>Writes the format to <paramref name="output"/>, which must be seekable and readable.</summary>
    public static void Encrypt(Stream input, Stream output, byte[] key)
    {
        AssertKey(key);
        using var aes = Aes.Create();
        aes.Key = key[..32];
        aes.GenerateIV();
        var start = output.Position;
        output.Write(Magic);
        output.WriteByte(1);
        output.Write(aes.IV);
        using (var encryptor = aes.CreateEncryptor())
        using (var crypto = new CryptoStream(output, encryptor, CryptoStreamMode.Write, leaveOpen: true))
            input.CopyTo(crypto);
        var end = output.Position;
        output.Position = start;
        using var mac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key.AsSpan(32));
        Feed(output, end - start, mac.AppendData);
        output.Position = end;
        output.Write(mac.GetHashAndReset());
    }

    /// <summary>Throws mac-mismatch before writing a byte when anything is off. <paramref name="input"/> must be seekable.</summary>
    public static void Decrypt(Stream input, Stream output, byte[] key)
    {
        AssertKey(key);
        var start = input.Position;
        var body = input.Length - start - MacSize;
        if (body < HeadSize + 16 || (body - HeadSize) % 16 != 0) throw new SyncException("mac-mismatch");
        using var mac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key.AsSpan(32));
        Feed(input, body, mac.AppendData);
        var stored = new byte[MacSize];
        input.ReadExactly(stored);
        if (!CryptographicOperations.FixedTimeEquals(mac.GetHashAndReset(), stored)) throw new SyncException("mac-mismatch");

        input.Position = start;
        var head = new byte[HeadSize];
        input.ReadExactly(head);
        if (!head.AsSpan(0, 4).SequenceEqual(Magic) || head[4] != 1) throw new SyncException("mac-mismatch");
        using var aes = Aes.Create();
        aes.Key = key[..32];
        aes.IV = head[5..];
        try
        {
            using var decryptor = aes.CreateDecryptor();
            using var crypto = new CryptoStream(output, decryptor, CryptoStreamMode.Write, leaveOpen: true);
            Feed(input, body - HeadSize, chunk => crypto.Write(chunk));
            crypto.FlushFinalBlock();
        }
        catch (CryptographicException) { throw new SyncException("mac-mismatch"); } // the AES half of the key is wrong
    }

    private delegate void Chunk(ReadOnlySpan<byte> data);

    private static void Feed(Stream source, long count, Chunk take)
    {
        var buffer = new byte[65536];
        while (count > 0)
        {
            var read = source.Read(buffer, 0, (int)Math.Min(buffer.Length, count));
            if (read <= 0) throw new SyncException("mac-mismatch");
            take(buffer.AsSpan(0, read));
            count -= read;
        }
    }

    public static void EncryptFile(string input, string output, byte[] key) => Transform(input, output, key, Encrypt);

    public static void DecryptFile(string input, string output, byte[] key) => Transform(input, output, key, Decrypt);

    // to a temp file beside the output, renamed on success: a failure never leaves a partial output
    private static void Transform(string input, string output, byte[] key, Action<Stream, Stream, byte[]> core)
    {
        AssertKey(key);
        var temp = $"{output}.tmp-{Guid.NewGuid():N}";
        using var source = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            using (var target = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None)) core(source, target, key);
            File.Move(temp, output, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>The same format, base64 (titleEnc in the index).</summary>
    public static string EncryptString(string text, byte[] key)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(text));
        using var output = new MemoryStream();
        Encrypt(input, output, key);
        return Convert.ToBase64String(output.ToArray());
    }

    public static string DecryptString(string text, byte[] key)
    {
        byte[] bytes;
        try { bytes = Convert.FromBase64String(text); }
        catch (FormatException) { throw new SyncException("mac-mismatch"); }
        using var input = new MemoryStream(bytes);
        using var output = new MemoryStream();
        Decrypt(input, output, key);
        return Encoding.UTF8.GetString(output.ToArray());
    }
}

/// <summary>The derived key, DPAPI-protected for this user with the salt as entropy: sync-key.bin, shared with PowerShell.</summary>
public static class SyncKeyCache
{
    public static void Save(byte[] key, SyncKdf kdf, string path)
    {
        SyncCrypto.AssertKey(key);
        var blob = ProtectedData.Protect(key, SyncCrypto.Salt(kdf), DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = $"{path}.tmp-{Guid.NewGuid():N}";
        try
        {
            File.WriteAllBytes(temp, blob);
            File.Move(temp, path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    /// <summary>Null for no file, another salt, a damaged file, or a key that fails the record's keyCheck.</summary>
    public static byte[]? Get(SyncKdf kdf, string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var key = ProtectedData.Unprotect(File.ReadAllBytes(path), SyncCrypto.Salt(kdf), DataProtectionScope.CurrentUser);
            return key.Length == 64 && SyncCrypto.Matches(key, kdf) ? key : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException) { return null; }
    }
}
