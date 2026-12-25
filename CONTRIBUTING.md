# Contributing

Contributions of any size are welcome, including typo fixes and bug reports.

## Getting set up

The app is in `app-next`: `core` (logic) and `host` (window, tray) are C#, `ui` is the page. You
need the .NET 10 SDK and Node.js.

```powershell
.\app-next\SessionManager.bat -Build
.\app-next\SessionManager.bat
```

`app-next\dev.ps1` starts it for development.

## Before you open a pull request

```powershell
powershell -ExecutionPolicy Bypass -File .\app-next\check.ps1
```

It builds the host, runs the xUnit tests, and type checks, tests and builds the page. The tests
use temporary folders and never read real chats.

Then run the app: most of what it does touches real processes, windows and profile folders. If
you touched launching or shortcuts, check that a profile opened from a desktop shortcut shows a
visible Claude window.

`tests\fixtures` holds the sample files of the tests, and `app-next\tests\Golden` what the
earlier PowerShell app gave for them. `mcp` is the harness-transcripts server the app registers.

## Style

Match what is already there. Comments explain why something is done, not what the line does. If
a piece of code works around a Windows quirk, say so, because the next person will otherwise
remove it.

## Reporting bugs

Open an issue with your Windows version, whether your Claude desktop is the Store build or an
installer build, and the contents of `%LOCALAPPDATA%\ClaudeProfiles\switcher-error.log` if
there is anything in it.

Issues here are public and permanent: replace your Windows username with `USERNAME` in paths,
logs and screenshots.
