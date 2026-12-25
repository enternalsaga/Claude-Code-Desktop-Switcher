# SessionJanus (Session Manager)

**Run several Claude desktop accounts on one Windows PC, side by side, and manage their chats.**

It also lists Codex and Antigravity profiles, moves chats between accounts, syncs them through
Google Drive, and shows what they take in storage. The app lives in [`app-next`](app-next). It
replaced the PowerShell window (`ClaudeSwitcher.ps1`), which is still in the git history.

## Quick start

You need Windows 10 or 11, the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
and [Node.js](https://nodejs.org). An SDK installed without admin rights in
`%USERPROFILE%\.dotnet` works too.

```powershell
git clone https://github.com/enternalsaga/Claude-Code-Desktop-Switcher.git
.\Claude-Code-Desktop-Switcher\app-next\SessionManager.bat
```

The first start builds the app. Later starts open the last build. After a `git pull`, quit the
app and build again:

```powershell
.\app-next\SessionManager.bat -Build
```

The app runs from this folder, so its shortcuts stop working when the folder is moved.

## Command line

| Command | Does |
| --- | --- |
| `SessionManager.bat` | Open the window |
| `SessionManager.bat -Build` | Build the app, without starting it |
| `SessionManager.bat -Launch Work` | Open a profile, or bring it forward if it is open |
| `SessionManager.bat -AddAccount` | Add a Claude account |
| `SessionManager.bat -Tray` | Start in the tray without the window |

If Claude is not found, set `"ClaudePath"` in `%LOCALAPPDATA%\ClaudeProfiles\settings.json` to
the full path of `Claude.exe`. Errors are written to `switcher-error.log` in the same folder.

## Environment variables and launch flags per account

To give one account's Claude its own environment variables (for example for an MCP
server it runs), add `ProfileEnv` to `%LOCALAPPDATA%\ClaudeProfiles\settings.json`,
keyed by the profile's folder name without `ClaudeProfile-`:

```json
"ProfileEnv": { "Work": { "MY_VAR": "value" } }
```

The switcher sets them only for the Claude it starts, then restores its own. They apply
only when that account's Claude starts fresh: if it is already running, Electron hands
the launch to the running copy, which keeps the environment it started with. Quit it
from the tray first. On the Store build, `Default` opened from the switcher starts
through the shell and does not get them. Names must be letters, digits and `_`, not
starting with a digit; others are skipped.

Extra command line flags for one account work the same way, under `ProfileArgs`, as one
string or as a list:

```json
"ProfileArgs": { "Work": "--enable-logging --v=1" }
"ProfileArgs": { "Personal": ["--lang", "fr-FR"] }
```

They go on every launch of that account, from the window, the tray, its shortcuts,
`-Launch` and links, so existing shortcuts pick them up without being made again. The
same two limits apply: a copy that is already open keeps the flags it started with, and
`Default` on the Store build starts through the shell, which takes none.

## How it works

The Claude desktop app is built on Electron, and Electron honours `--user-data-dir`. A
profile is nothing more than a directory with its own cookie jar, Local Storage and
`config.json`, so each one is a fully independent login. Electron's single instance lock is
per directory too, which is why instances pointed at different directories run side by side
instead of focusing each other.

```mermaid
flowchart LR
    S["Switcher<br/>window, tray, shortcuts"]
    S -->|shell:AppsFolder| D["Claude<br/>Default"]
    S -->|--user-data-dir| W["Claude<br/>Work"]
    S -->|--user-data-dir| P["Claude<br/>Personal"]
    D --- DD[("Claude's own data<br/>never touched")]
    W --- WD[("ClaudeProfile-Work")]
    P --- PD[("ClaudeProfile-Personal")]
```

Claude ships in two shapes on Windows, and the switcher detects whichever you have:

| Build | Executable | Default profile data |
| --- | --- | --- |
| Store / MSIX | inside the package's `WindowsApps` folder | `%LOCALAPPDATA%\Packages\Claude_<id>\LocalCache\Roaming\Claude` |
| Installer | for example `%LOCALAPPDATA%\AnthropicClaude` | `%APPDATA%\Claude` |

<details>
<summary><b>Details that matter</b></summary>

- **`Default` is never touched.** On the Store build it is started through the shell app model
  rather than by running the `.exe`, so it keeps full package identity: `claude://` links, the
  native messaging host and auto update behave exactly as before. Profiles this tool creates
  live in `%LOCALAPPDATA%\ClaudeProfile-<name>`, nowhere near Claude's own data.
- **Profile folders sit directly under `%LOCALAPPDATA%`** because Cowork needs it. When a
  Cowork task runs locally, its Windows service is told only the profile folder's name and
  looks for the Linux VM image in `%LOCALAPPDATA%\<name>`, refusing junctions, so in a nested
  folder the VM never starts. Earlier versions kept profiles in
  `%LOCALAPPDATA%\ClaudeProfiles\<name>`; each one moves to its new place the next time the
  switcher starts. A profile that is open at that moment stays where it is, is still used
  from there, and moves on a later start.
  A junction left at the old place keeps absolute paths Claude stored in the profile
  (a Code chat without a project folder, for one) resolving. Cowork never sees it.
- **Sign-in routing is off until you turn it on.** It then writes the `claude://` handler under
  `HKCU\Software\Classes\claude`, a `ClaudeProfileRouter.claude` entry beside it, and an entry
  under `HKCU\Software\ClaudeProfileSwitcher` and `HKCU\Software\RegisteredApplications` so
  that Settings can offer it as an app for `claude://` links. Claude's own handler is saved to
  `.switcher\claude-handler-backup.json` first and put back when routing is turned off. Claude rewrites its
  handler every time it starts, so the switcher takes it back whenever it notices.
- **The router never logs a link**, because a sign-in link carries a one-time code. It
  refuses any link that is not `claude://` followed by ordinary URL characters, and decides
  whether an account is signed in from the presence and length of keys in its `config.json`,
  never from the token itself. `.switcher\sign-in-router.log` records where each sign-in went.
- **Install paths contain the version number**, so they change with every update. Shortcuts
  resolve the executable when clicked and carry their own icon files, so they keep working
  and keep their icons after Claude updates itself.
- **Taskbar buttons** are grouped by an identifier called the AppUserModelID, and every Claude
  window carries the same one. The switcher gives each extra account's window an identifier
  of its own, with the badged icon, in the moment between Claude creating the window and
  showing it. Windows reads a button's icon once per identifier, so the badge letter is part
  of it: a rename that changes the letter gives the window a new identifier and a new icon.
  Nothing is written to the registry, and Claude drops the identifier when it restarts.
- **Running detection** only counts the desktop app's own process. The Claude Code CLI is also
  called `claude.exe` and the desktop app starts one per Code session; those are ignored.
- **Renaming** changes a label only. The folder name is a profile's permanent id, because
  Electron stores absolute paths inside its data.
- **Chat transfer** copies the small per-chat file the desktop app keeps under
  `claude-code-sessions\<account>\<organisation>` into the other profile, re-pointed at that
  profile's account. The transcript itself is kept by Claude Code outside the profile.

</details>

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) and the [Code of Conduct](CODE_OF_CONDUCT.md).

## Disclaimer

Unofficial, and not affiliated with, endorsed by, or supported by Anthropic. It uses only
documented Electron command line switches and does not modify the Claude application. Using
multiple accounts is subject to Anthropic's terms of service.

## License

MIT, see [LICENSE](LICENSE).
