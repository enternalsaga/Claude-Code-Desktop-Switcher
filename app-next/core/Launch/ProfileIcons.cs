using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Switcher.Core;

/// <summary>A profile's badged icon, as a file and as a window icon.</summary>
public interface IProfileIcons
{
    /// <summary>The .ico of the profile, made when it is missing.</summary>
    string PathFor(ProfileListItem profile);

    /// <summary>The 256 px window icon. It lives as long as this object: a window draws with the handle it was given.</summary>
    nint Handle(ProfileListItem profile);
}

/// <summary>
/// Claude's icon with the profile's colour and letter (New-BadgedBitmap, Save-IconFile, Get-ProfileIconPath). Shortcuts point at
/// these copies because the path of Claude.exe changes with every Store update.
/// </summary>
public sealed class ProfileIcons(string iconDirectory, Func<string> claudeExe, Func<string, Color> color) : IProfileIcons
{
    private static readonly int[] Sizes = [16, 24, 32, 48, 256];
    private readonly Dictionary<string, nint> _handles = new(StringComparer.OrdinalIgnoreCase);

    public string PathFor(ProfileListItem profile) => PathFor(profile.Id, profile.IsDefault ? "" : TaskbarIdentity.BadgeLetter(profile.Name));

    /// <summary>
    /// The letter is part of the file name because Explorer caches icons by path. <paramref name="badge"/> overrides the
    /// profile's colour.
    /// </summary>
    public string PathFor(string id, string letter, Color? badge = null, bool refresh = false)
    {
        var file = Path.Combine(iconDirectory, (letter.Length > 0 ? $"{id}-{letter}" : id) + ".ico");
        if (File.Exists(file) && !refresh) return file;

        Directory.CreateDirectory(iconDirectory);
        var stale = new Regex("^" + Regex.Escape(id) + "(-.)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        foreach (var old in Directory.GetFiles(iconDirectory, "*.ico").Where(f => stale.IsMatch(Path.GetFileNameWithoutExtension(f))))
        {
            try { File.Delete(old); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        using var source = BaseImage();
        var fill = badge ?? (letter.Length > 0 ? color(id) : Color.Empty);
        var frames = Sizes.Select(size =>
        {
            using var frame = Badged(source, size, letter, fill);
            using var png = new MemoryStream();
            frame.Save(png, ImageFormat.Png);
            return (Size: size, Png: png.ToArray());
        }).ToList();
        Save(file, frames);
        return file;
    }

    public nint Handle(ProfileListItem profile)
    {
        var letter = TaskbarIdentity.BadgeLetter(profile.Name);
        var key = $"{profile.Id}|{letter}";
        lock (_handles)
        {
            if (_handles.TryGetValue(key, out var known)) return known;
            // 256 px: Windows 11 applies a smaller icon to the window frame only and leaves the taskbar button as it was
            using var source = BaseImage();
            using var bitmap = Badged(source, 256, letter, color(profile.Id));
            return _handles[key] = bitmap.GetHicon();
        }
    }

    private Bitmap BaseImage()
    {
        var exe = claudeExe();
        var handles = new nint[1];
        var ids = new uint[1];
        if (PrivateExtractIcons(exe, 0, 256, 256, handles, ids, 1, 0) >= 1 && handles[0] != 0)
        {
            try
            {
                using var icon = Icon.FromHandle(handles[0]);
                return icon.ToBitmap();
            }
            finally { DestroyIcon(handles[0]); }
        }
        using var associated = Icon.ExtractAssociatedIcon(exe) ?? throw new FileNotFoundException("no icon", exe);
        return associated.ToBitmap();
    }

    private static Bitmap Badged(Image source, int size, string letter, Color fill)
    {
        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.DrawImage(source, 0, 0, size, size);
        if (letter.Length == 0) return bitmap;

        var d = (int)Math.Round(size * 0.6);
        var ring = Math.Max(1, (int)Math.Round(size / 24.0));
        g.FillEllipse(Brushes.White, size - d - ring, size - d - ring, d + ring, d + ring);
        using var brush = new SolidBrush(fill);
        g.FillEllipse(brush, size - d, size - d, d - ring, d - ring);
        // below this size a letter is an unreadable smudge; the colour alone still tells them apart
        if (size < 24) return bitmap;
        using var font = new Font("Segoe UI Semibold", (float)(d * 0.52), FontStyle.Bold, GraphicsUnit.Pixel);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(letter, font, Brushes.White, new RectangleF(size - d, size - d, d - ring, d - ring), format);
        return bitmap;
    }

    // PNG-compressed frames, which every Windows version this supports can read
    private static void Save(string file, IReadOnlyList<(int Size, byte[] Png)> frames)
    {
        using var writer = new BinaryWriter(File.Create(file));
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)frames.Count);
        var offset = 6 + 16 * frames.Count;
        foreach (var (size, png) in frames)
        {
            var dimension = (byte)(size >= 256 ? 0 : size);
            writer.Write(dimension);
            writer.Write(dimension);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write((uint)png.Length);
            writer.Write((uint)offset);
            offset += png.Length;
        }
        foreach (var (_, png) in frames) writer.Write(png);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int PrivateExtractIcons(string file, int index, int width, int height, nint[] icons, uint[] ids, int count, int flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint icon);
}
