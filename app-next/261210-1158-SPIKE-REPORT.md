# Spike report: .NET + WebView2 (2026-12-10)

## Verdict: GO

The dev loop is fast (UI edits in under 0.1 s, C# method edits in about 0.1 s, a forced restart in under 3 s), the real data reads in half a second without blocking the window, and nothing new lands on drive C.

## Run it
```
.\dev.ps1              # Vite on a free port from 5317 + dotnet watch; DevTools open
.\dev.ps1 -Dist        # no dev server, the host loads ui\dist (npm run build in ui first)
.\check.ps1            # dotnet build, dotnet test, npm run build
```

## Picks
- **WinForms**, not WPF: the window is one WebView2 control, so WPF's layout and XAML would carry nothing. It also builds smaller and is what the current app's authors already know. The WebView2 package drags in its WPF control too; `Directory.Build.targets` drops it.
- **No UI framework** (plain TypeScript + Vite): 600 rows render in about 20 ms and scroll at 60 fps using CSS `content-visibility`, with no virtualisation code. Total JS shipped: 3.2 kB. If the real UI grows many interactive states, Preact is the next step; nothing in the bridge depends on the choice.

## Measured (this machine, warm disk cache)
| What | Result |
|---|---|
| CSS save to visible | 29 to 35 ms (hot module update) |
| TS save to visible | 61 to 92 ms (full page reload, chats read again from the cache) |
| C# method body, `dotnet watch` hot reload | 957 ms the first time, then 64 to 94 ms |
| C# rude edit, auto restart to rows on screen | 2.7 s |
| Cold start to 600 rows, `ui\dist` | 755, 775, 1014 ms; one run took 5465 ms (WebView2 itself took 4.5 s to come up) |
| Start to 600 rows, dev (page from Vite) | 679 to 717 ms from process start |
| Render 600 rows | 19 to 33 ms |
| Scroll, 240 frames | median 16.7 ms, p95 16.8 ms, max 16.9 ms |
| Read 551 records (Default profile) | 476 ms first, 2 to 4 ms cached; longest UI thread gap 28 ms |
| Other profiles | 145 chats 239 ms, 45 chats 85 ms |

Not a cold-boot number: the OS file cache was warm for every start.

## Which C# changes force a restart
| Edit | Result |
|---|---|
| Method body | applied live |
| New method, new field | applied live |
| New record property, new record parameter | applied live |
| Add an interface to a type | restart (automatic) |
| Change a P/Invoke declaration | restart (automatic) |
| Startup code (`MainForm` constructor or `StartAsync`) | applies, but that code already ran: restart with Ctrl+R to see it |

`dotnet watch` prints a harmless warning about `WinFormsMetadataUpdateHandler` on some edits.

## Checks
- Real data, read only: 551 records for Default, the same count as the record file names on disk; Default quota (5h empty, 7d 71 %) matches `Read-ClaudeUsageHistory`.
- Restart Manager: Default's `lockfile` is reported held by `Claude` (pid). `RmShutdown` is not declared.
- Window AppUserModelID reads back as `enternalsaga.ClaudeSwitcher.Next` (since the rename to Session Manager on 2026-12-10: `enternalsaga.SessionManager`).
- `dotnet build` 0 warnings, `dotnet test` 3/3, `npm run build` green.

## Disk
| Folder | Size |
|---|---|
| host bin + obj | 2.4 MB |
| tests bin + obj | 7.4 MB |
| ui node_modules | 44.5 MB |
| .webview2 (browser profile of the spike) | 16.3 MB |
| H:\.nuget-packages | 127.9 MB |
| H:\.npm-cache | 101.9 MB |
| H:\.nuget-cache (NuGet HTTP/plugin/scratch) | 29 MB |

No new package folder in `C:\Users\NBA\.nuget\packages`, and no NuGet HTTP cache file written on C: during the spike.

## Awkward
- `nuget.config` moves only the package folder. NuGet's HTTP, plugin and scratch caches move only through environment variables; `env.ps1` sets them for its own process (nothing user- or system-wide). A bare `dotnet restore` typed by hand would still write the HTTP cache under `%LOCALAPPDATA%\NuGet` on C:.
- npm 11 skips install scripts (esbuild) with a warning; the build works.
- Newer Store builds of Claude keep Default's data and `lockfile` in `%LOCALAPPDATA%\Claude-Data`, not in the profile path. The first version of "who holds this profile" looked in the wrong place; fixed.
- A record is about 400 kB; `Utf8JsonReader` skips the nested parts, so no hand-written scanner like the PowerShell one is needed.
- The fixtures folder of the repo has no `local_*.json` chat record, so `tests\Fixtures\sessions` is new synthetic data; the quota fixtures are copied.
- Nothing outside `app-next\` changed; bin, obj, node_modules, dist and .webview2 are ignored by `app-next\.gitignore`.

## Not covered
Writing anything (copy, move, sync), profile launch, tray, Codex and Antigravity, high-DPI check, a start from a cold boot.

`tools\measure.mjs` reproduces the numbers over the DevTools protocol (`.\dev.ps1 -CdpPort 9333 -NoDevTools`).
