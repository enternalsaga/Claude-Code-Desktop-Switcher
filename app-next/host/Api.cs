using System.Diagnostics;
using System.Text.Json;
using Switcher.Core;

namespace Switcher;

/// <summary>The methods the UI can call. Everything here only reads.</summary>
public sealed class Api(Bridge bridge, Stopwatch started, Form window)
{
    public void Register()
    {
        bridge.Handle("ping", _ => Task.FromResult<object?>(new { reply = Pong() }));
        bridge.Handle("app.info", _ => Task.FromResult<object?>(new { appUserModelId = Win32.GetWindowAppId(window.Handle), pid = Environment.ProcessId }));
        bridge.Handle("profiles.list", async _ => await Task.Run(() => (object?)ProfileStore.Local().List().Select(p => new
        {
            p.Id, p.Name, p.IsDefault, quota = QuotaReader.Read(p, DateTime.UtcNow),
        }).ToList()));
        bridge.Handle("chats.list", ListChatsAsync);
        bridge.Handle("locks.who", async args =>
        {
            var profile = Find(args);
            // newer Store builds keep Default's data (and its lockfile) beside the session root, not in the profile path
            var file = profile.UsageDirs.Select(d => Path.Combine(d, "lockfile")).FirstOrDefault(File.Exists) ?? Path.Combine(profile.Path, "lockfile");
            return await Task.Run(() => (object?)new { file, holders = File.Exists(file) ? RestartManager.WhoHolds(file) : [] });
        });
        bridge.Handle("ui.rendered", args =>
        {
            Console.WriteLine($"host: UI rendered {args.GetProperty("rows").GetInt32()} rows, {started.ElapsedMilliseconds} ms after process start; render {args.GetProperty("renderMs").GetDouble():0} ms");
            return Task.FromResult<object?>(new { sinceStartMs = started.ElapsedMilliseconds });
        });
    }

    // edited by the hot reload measurement
    private static string Pong() => "pong";

    private static ClaudeProfile Find(JsonElement args)
    {
        var id = args.GetProperty("profileId").GetString();
        return ProfileStore.Local().List().FirstOrDefault(p => p.Id == id) ?? throw new InvalidOperationException($"no profile '{id}'");
    }

    private async Task<object?> ListChatsAsync(JsonElement args)
    {
        var profile = Find(args);
        // the longest pause of the UI thread while the records are read: a timer on that thread notices when it is blocked
        var clock = Stopwatch.StartNew();
        long last = 0, longestGap = 0;
        using var beat = new System.Windows.Forms.Timer { Interval = 15 };
        beat.Tick += (_, _) => { var now = clock.ElapsedMilliseconds; longestGap = Math.Max(longestGap, now - last); last = now; };
        beat.Start();
        var chats = await Task.Run(() => ChatReader.Read(profile.SessionRoot, (done, total) => bridge.Emit("chats.progress", new { done, total })));
        longestGap = Math.Max(longestGap, clock.ElapsedMilliseconds - last);
        return new { chats, readMs = clock.ElapsedMilliseconds, uiThreadLongestGapMs = longestGap };
    }
}
