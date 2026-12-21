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

Tap the Windows key, type a couple of letters and press Enter. Everything else is yours to arrange: what's pinned, where the menu opens, what sits along the bottom and how it looks. Win+key shortcuts keep working, and holding the Windows key brings up the normal Start menu.

## Getting started

Download from the [latest release](https://github.com/Nvnx/NewStart/releases/latest). You need Windows 11, or Windows 10 version 2004 or later.

- **`NewStart-Setup.exe`** installs it for your account, no admin rights needed. Remove it from **Settings > Apps**.
- **`NewStart.exe`** is the portable version. It keeps its settings in a `NewStart data` folder beside it.

Then press the Windows key. NewStart also has a tray icon: left-click for the menu, right-click for Settings and Exit.

## Searching

<p align="center">
  <img src="screenshots/search.webp" alt="Searching for sound finds the Sound Recorder app, two Settings pages and a web search">
</p>

Apps and Settings pages show up as you type, then files, folders and a web search.

- **Sums and conversions:** `12*8` or `5 km in mi`. Enter copies the answer.
- **Narrow it down** with the chips under the box (Tab steps through them) or a prefix: `app:`, `set:`, `file:`, `folder:`, `web:`.
- **Ctrl+P** pins or unpins the selected result.

## Pinning and arranging

- Right-click an app, drop files onto the menu, or use **+** to pin a website, file or folder.
- Drag tiles to reorder them, or onto each other to make a folder. **+ > New group** adds a named section.
- **+ > Pin a folder to open in Start** shows that folder's files right in the menu.
- The footer holds Power plus the buttons you pick, including Wi-Fi, Bluetooth, volume and dark mode switches, or your own.
- Right-clicking the taskbar Start button opens a quick menu like Windows' own, which you can rearrange.

<p align="center">
  <img src="screenshots/all-apps.webp" alt="The All apps list, grouped by letter">
</p>

## Settings

<p align="center">
  <img src="screenshots/settings.webp" alt="NewStart settings showing the Layout section">
</p>

| Section | What you can change |
| --- | --- |
| Profiles | Save your whole setup and switch between setups |
| Opening | Windows key, taskbar Start button, a shortcut for the built-in menu, start at sign-in |
| Layout | Centred or left, compact or standard, search box position, pins per row, Recommended, menu height |
| Footer | Account picture and which buttons show, including your own |
| Search | Web search, instant file search, search engine |
| Appearance | Light or dark, acrylic, mica or solid, accent colour, Start button logo |
| Maintenance | Updates, bug reports, the log, back up and restore |

## If something goes wrong

- **Hold the Windows key**, or use **Windows Start menu** in the tray, to get the built-in menu.
- After two crashes in a row, NewStart starts in safe mode and leaves the Windows key alone.
- If it won't start at all, run `NewStart.exe --repair` to give Start back to Windows.
- If the taskbar acts up, turn off **Open from the taskbar Start button** in **Settings > Opening**.

NewStart checks for updates once a day and asks before installing. **Report a bug** is in the tray menu.

## Development

Needs the .NET 8 SDK. `dotnet run --project NewStart` runs it (add `--show` to open the menu, or `--no-hook` to leave the Windows key alone), `dotnet test NewStart.sln -c Release` runs the tests, and `.\build.ps1` builds both downloads into `dist`. How it works inside is in [docs/how-it-works.md](docs/how-it-works.md).

## License

Free to use, but not open source. See [LICENSE.txt](LICENSE.txt).
