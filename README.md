# NewStart

A Start menu replacement for Windows 11, in the spirit of Start11. It claims the Windows key (and
optionally the taskbar Start button), and puts up its own menu: pinned tiles, a full all-apps list,
and search across apps, Settings pages and indexed files.

## Installing

Download from the [releases page](https://github.com/Nvnx/NewStart/releases/latest):

- **`NewStart-Setup.exe`** installs for the current user into `%LOCALAPPDATA%\Programs\NewStart`,
  with a Start Menu entry and (ticked by default) "Start NewStart when I sign in". No admin rights
  needed. Uninstall from Settings → Apps; it closes NewStart properly first, so the built-in Start
  menu is handed back.
- **`NewStart.exe`** is the same program as a single portable file. Put it where it will live and
  run it. It keeps its settings in a `NewStart data` folder beside itself, so the two travel
  together; see [Where settings live](#where-settings-live).

Needs Windows 10 version 2004 or later (built for Windows 11). Nothing else needs installing.

## Start button logo

Settings → Appearance → **Start button logo** swaps the Windows logo on the taskbar's Start button
for NewStart's, in colour or in cream (made for a dark taskbar). It is a small click-through window
laid over the button, so nothing in Windows is changed and the Windows logo is back as soon as it is
switched off or NewStart exits. It fills in behind itself with the taskbar's colour, which can show
as a faint square on a taskbar made fully transparent by another app.

## Updates

NewStart looks for a newer [release](https://github.com/Nvnx/NewStart/releases) 30 seconds after it
starts and once a day after that, and shows a notification when there is one. Nothing is installed
without your say-so. Turn off Settings → Maintenance → **Check for updates automatically** and it
only contacts GitHub when you ask. **Check for updates** is in the tray menu and on that same
Settings row.

- An installed copy downloads the new `NewStart-Setup.exe` and runs it silently. The setup asks the
  running copy to exit, installs, and starts the new version.
- The portable `NewStart.exe` downloads the new exe, swaps it in over itself and restarts.
- A build run from source opens the release page instead.

A download is only used if it comes from this repository's release downloads, is a Windows program,
and matches the SHA-256 checksum GitHub publishes for that file. `NEWSTART_RELEASE_API` points the
check at another address, for testing.

## Releasing

1. Bump `<Version>` in `NewStart/NewStart.csproj` and get that onto `main`.
2. Tag that commit `v<version>` (for example `v1.0.1`) and push the tag.

Pushing the tag is the only thing that starts `.github/workflows/release.yml`; branch pushes and
pull requests build nothing. It refuses a tag that is not `vX.Y.Z`, does not match `<Version>`, or
is not on `main`; then it builds, runs the tests, runs `build.ps1` and creates the release as a
draft with `NewStart.exe` and `NewStart-Setup.exe` attached, publishing it only once both are up.
Any failure along the way leaves no release (at most a draft, which the updater ignores).

`.\build.ps1` still builds the same two files locally into `dist\` (needs the .NET 8 SDK and Inno
Setup 6: `winget install JRSoftware.InnoSetup`), for trying a build before tagging it.

The releases have to stay publicly readable for the update check to work. It asks GitHub without
signing in.

## License

NewStart is free to use but is not open source. See [LICENSE.txt](LICENSE.txt): you may install
and use it, but not redistribute, modify or reverse-engineer it.

## Running it from source

`dotnet build` only compiles. To run from source:

```bash
dotnet run --project NewStart
```

The build needs the **.NET 8 SDK**; running the app needs the **.NET 8 Desktop Runtime**.

Nothing appears on screen at start-up — the app has no main window. It lives in the tray:
left-click the tray icon to open the menu, right-click for Settings, "Rebuild app list", Restart
and Exit. Pass `--show` if you want the menu up immediately.

Only one copy runs at a time; launching a second one says so and leaves. The tray's Restart waits
for the outgoing copy to exit before the new one claims the Windows key.

### Tests

```bash
dotnet test NewStart.sln -c Release
```

`NewStart.Tests` covers search (sums and conversions, scope prefixes, app ranking, the file name
index), pins (saving, loading, older and damaged files) and settings (loading, backup and restore,
profiles, where the data folder goes). Release, so it builds beside a Debug copy that is running
and holding its exe.

## Building the .exe

```bash
dotnet publish NewStart -p:PublishProfile=win-x64
```

That produces one self-contained `NewStart.exe` in `NewStart/bin/publish/` — around
95 MB, with the .NET runtime inside it, so the machine it runs on needs nothing installed. Trimming
is deliberately off: WPF resolves types by name out of compiled XAML, which a trimmer cannot see.

Put the .exe wherever it is going to live before switching on "Start with Windows" — the registry
entry records the path it was at when you ticked the box, and moving it afterwards leaves the entry
pointing at nothing.

### Renamed from StartMenuHost

The app was called **StartMenuHost**, and the name was not only on the window: it named the
folder under `%APPDATA%` holding the settings and the pinned tiles, and the value under the Run
key that starts it at logon. `Services/LegacyData.cs` brings both forward on first launch, before
the log opens — because it may be about to move the folder the log writes into. The Run entry is
re-pointed at the current executable rather than copied across, since the old one names an exe
the rename has taken away.

The C# namespace was renamed along with everything else; only the assembly and the folder names
were ever user-visible.

### Start with Windows

Settings → **Start with Windows**, which writes `NewStart` to
`HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Run`. Per-user, no elevation, and it shows up in
Task Manager's Startup tab like anything else.

## When it goes wrong

This app claims the Windows key and Ctrl+Esc — the only two keys the shell gives you for Start — and
hides the shell's own Start window to intercept the taskbar button. A fault in it is therefore a
desktop with no way into Start at all, and it starts at logon, so the fault would come back on every
boot. Four things stop that:

| If | Then |
| --- | --- |
| The menu is up but broken, or you want the real one | **Hold** the Windows key (~0.7 s) instead of tapping it, or use the tray's "Windows Start menu" item |
| A run crashed and left the shell's Start window hidden | The next run gives it back on start-up — `RestoreOrphans` in `Interop/ShellStartWindows.cs`, which validates handle, pid and process start time before un-hiding anything |
| The app won't start, and Start is dead | Run `NewStart.exe --repair`: hands the shell's windows back and exits without installing a single hook |
| Two runs in a row died within 30 s | The next run enters **safe mode** — no keyboard hook, no Start button watcher, Windows key back to the shell — and says so. `Services/RecoveryService.cs` |

The safe-mode count clears itself once a run survives 30 seconds, so a fault you have since fixed
does not leave the app permanently declawed.

### Bug reports

**Report a bug** is in the tray menu and in Settings → Maintenance. It opens a small window with an
optional note and an optional email for a reply, so **Send report** works with nothing typed.
Nothing is sent until you press it.

The report goes to `https://nvnx.dev/api/bug-report` and contains your note and email, NewStart's
version and build type, the Windows version, each monitor's size and position, whether the hooks
are installed, a few layout settings, and the end of `newstart.log`. Your profile folder, account
name and PC name are replaced with `<profile>`, `<user>` and `<computer>` before it leaves.
If sending fails the window says why and keeps what you typed.

To try it against a fake server, set `NEWSTART_BUG_API` to its address. It should answer `201`
with `{"ok": true}`, or an error status with `{"ok": false, "error": "text to show"}`.

### Command line

| Switch | Effect |
| --- | --- |
| `--show` | Open the menu immediately at start-up |
| `--settings` | Open the settings window at start-up |
| `--no-hook` | Run without claiming the Windows key or the Start button — useful for trying it out next to the built-in menu |
| `--repair` | Give the shell back any Start window a previous run left hidden, then exit |

## How it works

### App index — `Services/AppIndexService.cs`

Apps come from the **AppsFolder** shell namespace, the same source Windows' own All Apps list uses.
That gets packaged (Store/UWP) apps alongside Win32 ones, already de-duplicated and under the names
Windows shows for them. Scanning Start Menu `.lnk` files is kept only as a fallback. A
`FileSystemWatcher` on the Start Menu folders re-indexes a few seconds after an install or uninstall.

The list and its lookup tables are published as a single immutable snapshot, so a caller can never
observe a loaded index whose id lookup is still empty.

### Icons — `Services/IconService.cs`

Icons are pulled through `IShellItemImageFactory` and cached process-wide, keyed by app id. Three
things matter here:

- Extraction is **lazy**. `AppEntry.Icon` starts the fetch on first read and raises a change
  notification when the bitmap lands, so opening the menu never waits on the shell.
- Bitmaps are built from the DIB section's raw bits rather than `CreateBitmapSourceFromHBitmap`,
  which is what preserves the alpha channel — otherwise icons render with black corners.
- Every GDI handle is released on the thread that created it. Verified flat at 74 GDI objects
  across two full passes over every installed app.

### Shell threading — `Interop/ShellInterop.cs`

All shell COM runs on one background **STA** thread with a real message pump (`ShellWorker`).
Apartment-threaded coclasses such as `ShellLink` hand back a proxy when created from an MTA thread
and their interfaces often refuse to marshal; owning an STA avoids that, and the pump means a shell
extension calling back cannot deadlock us.

### The Windows key — `Hooks/KeyboardHook.cs`

The tricky part of replacing Start is claiming a *bare* Windows key press without breaking the
dozens of Win+key shortcuts.

The hook swallows the Win down stroke on arrival, because letting it through opens the shell's own
menu. If another key arrives before Win is released, the press was a shortcut after all: the
swallowed down stroke and the new key are re-injected together, in order, tagged in `dwExtraInfo` so
the hook ignores its own synthetic events. Releasing Win with nothing in between is ours. Ctrl+Esc
is claimed the same way, and uninstalling the hook releases any Win key it re-injected. Replayed
keys carry their original scan code and extended bit, so Win+arrow arrives as an arrow key.

The hook runs on a dedicated thread with its own message loop, not on the UI thread. Windows calls
a low-level hook on the thread that installed it and holds every keystroke in the system until it
returns; a busy UI thread was typing lag everywhere, and past `LowLevelHooksTimeout` Windows
silently removes the hook.

### Window composition — `StartMenuWindow.xaml`

The window keeps a real frame (`WindowChrome` with `GlassFrameThickness="-1"`) so DWM will composite
an acrylic or mica backdrop behind it, and `AllowsTransparency` stays **off** — a layered WPF window
falls back to software rendering for the whole surface. The caption buttons that frame implies are
stripped by clearing `WS_SYSMENU`. If DWM refuses the backdrop, the theme falls back to an opaque
tint rather than rendering over bare glass.

`WS_THICKFRAME` is kept on the window: DWM gives a window that cannot be resized its *small* corner
radius, so without it DWM's rounding comes out at 4px against the 8px of every other Windows 11
surface. Nothing can actually resize it — `ResizeBorderThickness` is zero, so no edge hit-tests as a
grip. The styles are re-checked before every open, because WPF rewrites them from its own view of
the window and a silently reverted style is not a crash, just a menu that looks wrong for the rest
of the session.

### Corners — backdrop *or* shape, never both

A system backdrop is composited by DWM **behind** the window frame, and takes no notice of a window
region. Cut the window to shape while it has one and the glass stays square underneath, filling the
corner the region just removed. This is not a subtle effect and it is not a bug to be worked around:
a 60px region returns success from `SetWindowRgn` and changes nothing but where WPF stops painting.

So the two treatments are one decision, made in `ApplyWindowComposition` from whether DWM granted a
backdrop:

| Backdrop | Corners | Edges |
| --- | --- | --- |
| Acrylic / Mica | `DWMWCP_ROUND` — 8px, all four, DWM's own | anti-aliased |
| Solid (or DWM refused) | `SetWindowRgn` — 12px top, 4px bottom | hard, stepped |

The shaped path is two round-rect regions, each clipped to the half it governs and unioned, re-cut
on every placement because a region is in window pixels and is only right for the size it was made
for. `RootBorder` gets the matching radii either way, so the tint ends on the same curve rather than
being sheared off mid-colour.

The stepping on the shaped path is not fixable from here. Only per-pixel window alpha can
anti-alias the edge of a window, and in WPF that means `AllowsTransparency`, which drops the whole
menu to software rendering.

### Size

The menu is as wide as the tiles-per-row setting needs (`PinnedColumns`, 5 by default) and no
wider, and as tall as its contents, between 400 and 700 DIPs. The height is worked out each time
the menu opens, while it is still cloaked, and then held until it closes, so it never resizes
under the pointer.

### All apps panel — `AllAppsFlyout`

By default All apps opens as a panel beside the menu instead of replacing the pinned grid
(Settings → Layout → "All apps opens" switches back). It is a window of its own so it gets the
same backdrop, and it never takes the foreground — `WS_EX_NOACTIVATE`, and `MA_NOACTIVATE` in
answer to `WM_MOUSEACTIVATE` in case WPF strips the style — so the menu keeps the keyboard and
drives the panel's selection with the arrow keys. Clicking a letter heading, or the A–Z button,
opens a letter grid for jumping.

### Opening and closing — `StartMenuWindow.Open` / `Dismiss`

The menu closes on any mouse button pressed outside this app's own windows, as the shell's does.
A low-level mouse hook (`Hooks/OutsideClickWatcher.cs`, on its own thread, installed only while
the menu is open) reports the press; whether it landed outside is decided on the UI thread from
window rectangles. Losing activation still closes it too, but on its own that missed a menu that
never got the foreground in the first place.

The backdrop sets the terms for both. Acrylic is drawn by DWM behind the window frame, where no
brush of ours can reach it: it arrives whole the instant the window is shown, whatever WPF is doing
with the opacity of its contents. Fading the content in therefore never faded the menu in — it put a
solid pane of frosted glass on screen and ghosted the tiles into it, and did the reverse on the way
out. (`WS_EX_LAYERED` would fade window and backdrop together, but WPF's `HwndTarget` strips that
style on every render pass unless `AllowsTransparency` is on, which costs hardware rendering.)

So the menu does not fade at all. It is **cloaked** (`DWMWA_CLOAK`) before it is shown, built and
laid out while invisible but still rendering — an ordinary `Hide` would not do, since a `ScrollViewer`
laid out in a hidden window settles on an empty viewport and never paints — and uncloaked once there
is a finished frame to show, on a short scale-and-rise settle. Closing mirrors it.

The reveal waits on `CompositionTarget.Rendering` **or** an 80ms timer, whichever comes first. The
frame is what we want to wait for; the timer is what we cannot do without, since a cloaked window is
not always one WPF chooses to render, and waiting on a render that never comes would leave the menu
shown, focused, swallowing every keystroke, and invisible.

Placement goes through `SetWindowPos` in physical pixels, sized for the target monitor's DPI, which
is what keeps it correct on mixed-DPI multi-monitor setups where `Window.Left`/`Top` are not.

Foreground is taken via `AttachThreadInput`. `SetForegroundWindow` alone is refused when the calling
process did not handle the most recent input — exactly our case, since the key press was consumed in
a hook while another app held focus.

> **Prewarming caveat.** The window is realised at start-up (handle + full layout pass) but
> deliberately **not** shown. Parking it off-screen to force a render leaves it on no monitor, and
> content laid out in that state — the pinned grid inside its `ScrollViewer` especially — never
> paints again once the window moves somewhere real.

### Web search — `Models/SearchEngine.cs`

The engines' addresses live in code rather than in settings, so an old settings file picks up a
corrected URL when one changes; only `Custom` keeps its address in the settings file, because
only that one is the user's to write.

A custom address takes `{q}` where the term goes. Without the token the term is appended, which
is what someone pasting a search URL straight out of their address bar will have meant. What it
produces is then parsed, and anything that is not absolute `http`/`https` is refused: launching
goes through the shell, which will open anything with a registered handler, and the box is free
text. The settings screen says so as you type, and will not save an unusable address as the
chosen engine — it keeps the text, but falls back to the default, rather than leaving a web result
that silently does nothing.

### Search

A search can be narrowed by prefix — `app:`, `set:`, `file:`, `folder:`, `web:` — or by the chips
under the box, which only write that prefix in; Tab and Shift+Tab step through them. The text
stays the single source of truth for which scope is in force.


Apps and Settings pages resolve from memory on every keystroke, so results are on screen before the
keystroke finishes. The Windows Search index is queried on a 180 ms debounce and merged in
underneath, guarded by a generation counter so a slow query cannot overwrite newer results.

Files and folders by name come from memory too — `Services/FileNameIndex.cs`. Twenty seconds after
start-up a below-normal thread lists Desktop, Documents, Downloads, Pictures, Music, Videos and
OneDrive (hidden and dot folders, `node_modules` and links left out; at most 250,000 names), and
watchers keep it current: a new or deleted file shows in the next keystroke, and a quiet rebuild
follows 20 seconds after things settle, at most every two minutes. Only names are held, and nothing
is written to disk. Settings → Search → **Instant file search** turns it off.

### Theming — `Services/ThemeService.cs`

Every theme brush lives in the application resources under a fixed key and is swapped wholesale;
the XAML binds them with `DynamicResource`, so a theme or accent change repaints in place without
rebuilding any window. `SystemEvents.UserPreferenceChanged` picks up Windows switching light/dark or
changing its accent colour.

## Settings

Stored in `settings.json` in the data folder (below), written atomically. Bookkeeping writes (launch
tallies, pin reorders) are coalesced into one disk hit a second later so nothing user-visible waits
on I/O.

### Where settings live

Settings, profiles, the log and the rest live in one folder:

- **Portable `NewStart.exe`**: `NewStart data` beside the exe, when that folder can be written to.
  The first time, it starts from whatever is in `%APPDATA%\NewStart` (copied, not moved). On a
  read-only folder it falls back to `%APPDATA%\NewStart`.
- **Installed copy, or a build from source**: `%APPDATA%\NewStart`. The installed copy lives in a
  writable folder too, but moving its data there would look like every pin vanishing.

The log's first lines say which folder is in use.

| Setting | Default | Notes |
| --- | --- | --- |
| `EnableReplacement` | `true` | Claim the Windows key |
| `ReplaceStartButton` | `true` | Also intercept the taskbar Start button |
| `MenuStyle` | `Windows11` | `Windows11` centres the menu; `Windows10` anchors it to the corner |
| `Theme` | `System` | `System` / `Dark` / `Light` |
| `Backdrop` | `Acrylic` | `Acrylic` / `Mica` / `Solid` |
| `UseSystemAccent` | `true` | Otherwise `AccentColor` is used |
| `ShowRecommended` | `true` | Recent files, topped up with frequently launched apps |
| `SearchWeb` | `true` | Offer a web search row |
| `IndexFileNames` | `true` | Keep file names in memory for instant file results |
| `SearchEngine` | `Google` | `Google` / `Bing` / `DuckDuckGo` / `Brave` / `Ecosia` / `Custom` |
| `SearchEngineUrl` | empty | Address behind `Custom`, with `{q}` where the term goes |
| `PinnedColumns` | `5` | Tiles per row |
| `FooterButtons` | Explorer, Recycle Bin, Terminal, Settings | Places beside Power; see `Models/FooterPlace.cs` for the rest |

Settings → About → **Back up** writes the whole file — settings, pins, groups — to a JSON file,
and **Restore** reads one back. "Start when I sign in" is kept from the machine doing the
restoring, since it names where that copy of the exe lives.

## Known limits

- **Start button interception** hides the shell's Start window when it appears
  (`Hooks/StartButtonWatcher.cs`). It only ever acts on a visible window whose class *and* owning
  process both match `StartMenuExperienceHost`, but it is the least defensive part of the app — turn
  it off in Settings if the taskbar misbehaves.
- The **Recommended** strip is empty when Windows' "show recently opened items" is off and nothing
  has been launched from this menu yet.
- Windows Search results depend on the index being healthy; if the provider is unavailable the app
  stops asking and falls back to apps and Settings only.
