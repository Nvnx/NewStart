<p align="center">
  <img src="assets/icon.png" width="88" alt="NewStart">
</p>

<h1 align="center">NewStart</h1>

<p align="center">
  A Start menu for Windows 11 that you set up your way.
</p>

<p align="center">
  <img src="https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-111111?style=flat-square" alt="Windows 10 | 11">
  <img src="https://img.shields.io/badge/.NET-8-111111?style=flat-square" alt=".NET 8">
</p>

<p align="center">
  <img src="screenshots/menu.webp" alt="The NewStart menu with a search box above a grid of pinned apps">
</p>

I thought the Windows 11 Start menu was ugly and clunky, so I made the one I wanted to use. Now I use it every day.

Tap the Windows key, type a couple of letters and press Enter. Your apps, settings and files come up as you type. Everything else is yours to arrange: what's pinned, where the menu opens, what sits along the bottom and how it looks. Your Win+key shortcuts keep working, and the normal Start menu is always one long press away.

## Getting started

You need Windows 11. It also runs on Windows 10 (version 2004 or later). Nothing else needs installing.

Download **`NewStart-Setup.exe`** from the [latest release](https://github.com/Nvnx/NewStart/releases/latest) and run it. It installs NewStart for your account (no admin rights needed) with a Start Menu entry and an option to start it when you sign in. It keeps itself up to date, and you can remove it from **Settings > Apps**.

**Portable version:** download **`NewStart.exe`** instead if you don't want anything installed. Put it in the folder where it will stay and run it. It keeps its settings in a `NewStart data` folder next to it, so the two travel together. If you tick **Start when I sign in** and later move the exe, tick it again so Windows can find it.

Once it's running, press the Windows key. NewStart also puts an icon in the tray: left-click it to open the menu, right-click it for Settings, profiles, updates and Exit.

## Searching

<p align="center">
  <img src="screenshots/search.webp" alt="Searching for sound finds the Sound Recorder app, two Settings pages and a web search">
</p>

Just start typing. Apps and Settings pages show up instantly, then files, folders and a web search.

- **Sums and conversions.** Type `12*8`, `sqrt(2)`, `5 km in mi` or `70 f to c` and the answer is the first result. Press Enter to copy it.
- **Narrow it down.** Click a chip under the search box, or press **Tab** and **Shift+Tab** to step through them. You can also type a prefix: `app:`, `set:`, `file:`, `folder:` or `web:`.
- **Pin from a search.** Press **Ctrl+P** on a result to pin it, or press it again to unpin.
- **Files by name, instantly.** NewStart keeps the names of the files in Desktop, Documents, Downloads, Pictures, Music, Videos and OneDrive in memory, so they show up as you type. It only keeps the names and saves nothing to disk. You can turn this off in **Settings > Search**.

## Pinning and arranging

- **Pin anything.** Right-click an app to pin it. You can also drop files onto the menu, or use the **+** button to pin a website, a file or a folder.
- **Drag tiles** to reorder them. Drop one tile onto another to make a folder.
- **Groups.** Use **+ > New group** to split your pins into named sections.
- **Folders that open in Start.** Use **+ > Pin a folder to open in Start**, and that folder's files open right inside the menu instead of in File Explorer.
- **All apps** lists every installed app from A to Z, in a panel beside the menu or in place of your pins. Click a letter to jump.

<p align="center">
  <img src="screenshots/all-apps.webp" alt="The All apps list, grouped by letter">
</p>

**The footer** along the bottom holds Power and the buttons you choose: File Explorer, your folders, Terminal, Task Manager, Settings, and switches for Wi-Fi, Bluetooth, volume and dark mode. You can also add your own buttons for an app, a file, a folder or a web address. Drag them in the footer to change the order.

**Right-click the taskbar Start button** for the same quick menu Windows has there (Device Manager, Terminal, Task Manager and so on). In Settings you choose what it holds and in what order.

## Settings

Open Settings from the tray icon or from the menu. Type in **Find a setting** to jump straight to one.

<p align="center">
  <img src="screenshots/settings.webp" alt="NewStart settings showing the Layout section">
</p>

| Section | What you can change |
| --- | --- |
| Profiles | Save everything, pins included, as a profile and switch between profiles here or from the tray |
| Opening | Open with the Windows key, open from the taskbar Start button, a shortcut for the built-in Start menu, start when you sign in |
| Layout | Centred like Windows 11 or on the left like Windows 10 (the taskbar icons move to match), compact or standard, search box at the top or bottom, pins per row, Recommended files, pinned pages, menu height, the Start button's right-click menu |
| Footer | Your account picture, the Windows Start menu button, which footer buttons show, and your own custom buttons |
| Search | Web search on or off, instant file search, and which search engine to use (Google, Bing, DuckDuckGo, Brave, Ecosia or your own address) |
| Appearance | Light, dark or match Windows. Acrylic, mica or a solid background. Windows' accent colour or one you pick. The NewStart logo on the taskbar's Start button, in colour or cream |
| Maintenance | Check for updates, report a bug, view the log, rebuild the app list, reset your pins, and back up or restore your settings and pins |

**Moving to another PC?** Use **Back up settings and pins** in Maintenance, then **Restore from a backup** on the new PC.

## Getting the normal Start menu back

- **Hold the Windows key** for a moment instead of tapping it.
- Use **Windows Start menu** in the tray menu, or the Windows button in the footer.
- Set your own shortcut under **Settings > Opening**.

If something goes wrong, NewStart is built to hand Start back to Windows:

- If NewStart crashes twice in a row right after starting, the next run starts in **safe mode**. The Windows key goes back to Windows until a run stays up for 30 seconds.
- If it won't start at all, run `NewStart.exe --repair`. That gives the built-in Start menu back and exits.
- If it crashed and left the built-in Start menu hidden, the next run brings it back.

## Updates

NewStart checks [GitHub releases](https://github.com/Nvnx/NewStart/releases) shortly after it starts and once a day after that. When there's a new version, it shows a notification, and nothing is installed until you say so. **Check for updates** is in the tray menu and in **Settings > Maintenance**, where you can also turn off the automatic check.

The installed version downloads the new setup and runs it, and the portable version swaps in the new exe and restarts. Before using a download, NewStart checks that it matches the checksum GitHub publishes for it.

## Bug reports

Choose **Report a bug** in the tray menu or in **Settings > Maintenance**. A small window opens where you can say what happened and leave an email if you'd like a reply. Both are optional, so **Send report** works with nothing typed. No account is needed, and nothing is sent until you press it.

The report goes to nvnx.dev and includes:

- NewStart's version, and whether it's the installed, portable or source version
- Your Windows version and monitor layout
- A few layout settings, and whether NewStart has the Windows key
- The end of NewStart's log

Your profile folder, user name and PC name are replaced with placeholders before anything is sent. If sending fails, the window shows why and keeps what you typed.

## Good to know

- **One copy at a time.** Starting NewStart again while it's running just says so.
- **Where your settings live.** For the installed version, they're in `%APPDATA%\NewStart`. For the portable version, they're in `NewStart data` next to the exe (or `%APPDATA%\NewStart` if that folder is read-only).
- **To quit**, right-click the tray icon and choose **Exit**. The built-in Start menu is back straight away.
- **To uninstall** the installed version, remove NewStart in **Settings > Apps**. It closes NewStart first and hands Start back to Windows. For the portable version, untick **Start when I sign in**, quit, then delete the exe and its `NewStart data` folder.
- **Recommended is empty?** It shows recent files, so it stays empty while Windows' "Show recently opened items" is off and you haven't opened anything from NewStart yet.
- **Taskbar acting up?** Turn off **Open from the taskbar Start button** in **Settings > Opening**. The Windows key keeps working.

## License

NewStart is free to use but isn't open source. See [LICENSE.txt](LICENSE.txt): you may install and use it, but not redistribute, modify or reverse-engineer it.

## Development

How the app works inside, and why, is in [docs/how-it-works.md](docs/how-it-works.md).

**Running from source** needs the .NET 8 SDK:

```powershell
dotnet run --project NewStart
```

There's no main window, so look for the tray icon, or pass `--show` to open the menu straight away. Other switches:

| Switch | What it does |
| --- | --- |
| `--show` | Open the menu at start-up |
| `--settings` | Open Settings at start-up |
| `--no-hook` | Leave the Windows key and Start button alone, to try it next to the built-in menu |
| `--repair` | Give back any Start window a previous run left hidden, then exit |

**Tests** cover search, pins and settings. They build in Release, so they work while a Debug copy is running:

```powershell
dotnet test NewStart.sln -c Release
```

**Trying a build locally:** `.\build.ps1` writes `NewStart.exe` and `NewStart-Setup.exe` to `dist` (the setup needs Inno Setup 6: `winget install JRSoftware.InnoSetup`). The exe is self-contained, with .NET inside it. Trimming is off because WPF finds types by name in compiled XAML, which a trimmer can't see.

### Releasing

Releases are built on GitHub, and only when you push a version tag. Ordinary pushes build nothing.

1. Bump `<Version>` in `NewStart/NewStart.csproj` and get that commit onto `main`.
2. Tag it with the same version and push the tag: `git tag v1.0.1`, then `git push origin v1.0.1`.

The [release workflow](.github/workflows/release.yml) refuses a tag that isn't `vX.Y.Z`, doesn't match `<Version>` or isn't on `main`. It then runs the tests, builds both files and publishes the release once both are uploaded. If anything fails, no release is published.

The releases have to stay public, because the update check asks GitHub without signing in. To test against a fake release or bug server, set `NEWSTART_RELEASE_API` or `NEWSTART_BUG_API` to its address.
