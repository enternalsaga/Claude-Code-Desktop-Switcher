# UI-2: high DPI, cold start, screenshots (2026-12-10)

## High DPI
- Per-monitor-v2 was already on (`ApplicationHighDpiMode`). The window itself was not scaled: its 1000x720 was physical pixels. It is now sized for 96 DPI, scaled by WinForms (`AutoScaleMode.Dpi`), has a 720x480 minimum and is kept inside the monitor's working area.
- Web content: `tools\shoot.mjs` at emulated 100 / 125 / 150 / 175 / 200 %: no page wider than the window, no control outside it; the 200 % shot, checked by eye, is sharp. This is the spike's page; the option-A template and its 1 px lines come with UI-1.
- Ctrl+wheel zoom of WebView2 is left on.
- Not checked here (both monitors run at 100 % and the setting was not touched): the window's own scaling above 100 % and a monitor move. It rests on code review and WinForms.

### Owner checks on real monitors
1. Run `.\check.ps1`, set one monitor to 150 % (and 125 / 175 / 200 % if you like), then `.\dev.ps1 -Dist`.
2. The window opens larger in step with the scale, wholly on the screen, with sharp title bar and text.
3. Drag it to a monitor at another scale and back: size follows, nothing blurs or clips.
4. At the start, the card is sharp and centred.

## Cold start
Warm starts of the built app (`node tools\measure.mjs start 8`), ms from process start:

| | min | median | max |
|---|---|---|---|
| window shown | 88 | 96 | 132 |
| WebView2 ready | 277 | 305 | 339 |
| page shown | 345 | 519 | 561 |
| rows on screen | 725 | 1161 | 1297 |

An earlier series of 12, before the card, had one start of 5223 ms (WebView2 ready at 4542 ms), like the spike's 5465 ms. So a start can exceed 2 s and the first-paint card is in.

**Choice: a card drawn natively** (`host\SplashCard.cs`), after the apxn launch card (colours, 600x300, square corners). Not a copied image: it would blur at 150-200 % and freeze the card's clock and log. Not "WebView2 before the form": the window would appear seconds later. Departures from the apxn card: Segoe UI instead of Inter (GDI cannot load woff2); no clock, log, buttons or fill animation.

### Owner steps for a real cold boot
1. Now: `.\check.ps1`
2. Restart Windows and log on. Start nothing else.
3. At once, in PowerShell: `node H:\AI_Software\Claude-Code-Desktop-Switcher\.worktrees\work3-ui2\app-next\tools\measure.mjs start 1` (after landing: the same path in the main checkout).
4. Send back the line with `windowMs`, `webviewMs`, `pageMs`, `rowsMs`.

## Screenshots
Start `.\dev.ps1 -CdpPort <port> -NoDevTools`, then `node tools\shoot.mjs --port <port> [--name n] [--scales 1,1.5] [--size 1000x720] [--eval js] [--wait js]`. Output goes to `.shots\` (ignored by git: it shows real chat titles).

## Checks
`check.ps1` green (0 warnings, 5/5 tests). Under `dev.ps1`: CSS 29-30 ms, TS 61-89 ms, C# method body 63-92 ms (first 578 ms). `MainForm` startup changes still need Ctrl+R.

## For other lanes
- UI-0: the `ui` / `csharp` / `rude` modes of `tools\measure.mjs` anchor on `host\Api.cs` and the spike's `main.ts`; once those move, they need new anchors. `start` does not depend on them. The host must keep printing the four timing lines.
