using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using NewStart.Hooks;
using NewStart.Interop;
using NewStart.Models;
using NewStart.Services;
using WinForms = System.Windows.Forms;

namespace NewStart
{
    public partial class App : System.Windows.Application
    {
        private WinForms.NotifyIcon?  _trayIcon;
        private KeyboardHook?         _keyboardHook;
        private StartButtonWatcher?   _startButtonWatcher;
        private StartButtonRightClick? _startRightClick;
        private StartButtonLogo?      _startLogo;
        private HotKeyService?        _hotKey;
        private StartMenuWindow?      _startMenu;
        private SettingsWindow?       _settingsWindow;

        public SettingsService SettingsService { get; } = new();
        public ThemeService    ThemeService    { get; } = new();
        public AppIndexService AppIndex        { get; } = new();
        public LaunchService   Launcher        { get; private set; } = null!;

        /// <summary>Lets the menu window distinguish a real shutdown from a dismiss.</summary>
        public bool IsShuttingDown { get; private set; }

        /// <summary>--no-hook: run without claiming the Windows key, for trying the menu out.</summary>
        private bool _hooksDisabled;

        /// <summary>Set when <see cref="RecoveryService"/> made this run stand aside.</summary>
        private bool _safeMode;

        /// <summary>True once start-up went past the early exits, so there is something to tear down.</summary>
        private bool _started;

        /// <summary>Dialogs shown for unhandled faults before the log takes over on its own.</summary>
        private const int MaxReportedFaults = 3;
        private int _reportedFaults;

        /// <summary>
        /// How long after handing over to the shell's Start menu our own menu refuses to reopen.
        /// A request to show our menu arriving in the moments right after the handover is the
        /// handover itself coming back round — the chord still under the user's fingers, the
        /// keystroke of a fallback, or whatever the shell does with the foreground on the way.
        /// Whichever it is, it is not the user asking for our menu.
        /// </summary>
        private const long HandoverGraceMs = 1200;

        private long _handoverUntil;

        /// <summary>
        /// How long to wait after hiding our menu before asking for the shell's.
        /// <para>
        /// Hiding a window that holds the foreground makes Windows choose a new foreground window,
        /// and it does that a beat later, on its own schedule. Injecting the keystroke before that
        /// lands meant Start opened and was immediately closed again by an activation already in
        /// flight — indistinguishable, from the outside, from the keystroke never arriving.
        /// </para>
        /// </summary>
        private static readonly TimeSpan HandoverDelay = TimeSpan.FromMilliseconds(250);

        // ── Lifetime ─────────────────────────────────────────────────────────

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // A guard is a copy that only waits for the running one to end. It claims nothing,
            // writes no log of its own and shows nothing: before any of that is set up, it leaves.
            if (e.Args.Any(a => a.Equals(GuardService.Switch, StringComparison.OrdinalIgnoreCase)))
            {
                new Thread(() =>
                {
                    try { GuardService.Watch(e.Args); }
                    finally { Dispatcher.InvokeAsync(Shutdown); }
                })
                { IsBackground = true, Name = "Guard" }.Start();
                return;
            }

            // Whatever folder this was started from is no place for the shell to look for the
            // programs the menu starts by name. Nothing here uses relative paths.
            try { Environment.CurrentDirectory = Environment.SystemDirectory; } catch { }

            _hooksDisabled  = e.Args.Any(a => a.Equals("--no-hook",  StringComparison.OrdinalIgnoreCase));
            bool openNow    = e.Args.Any(a => a.Equals("--show",     StringComparison.OrdinalIgnoreCase));
            bool openPrefs  = e.Args.Any(a => a.Equals("--settings", StringComparison.OrdinalIgnoreCase));
            bool repairOnly = e.Args.Any(a => a.Equals("--repair",   StringComparison.OrdinalIgnoreCase));
            bool restarted  = e.Args.Any(a => a.Equals(RestartedSwitch, StringComparison.OrdinalIgnoreCase));
            bool quiet      = e.Args.Any(a => a.Equals("--quiet",    StringComparison.OrdinalIgnoreCase));

            // --repair is exempt: it is for a desktop the running copy may be the cause of.
            if (!repairOnly && !ClaimSingleInstance(restarted))
            {
                MessageBox.Show("NewStart is already running — its icon is in the notification area.",
                                "NewStart", MessageBoxButton.OK, MessageBoxImage.Information);
                IsShuttingDown = true;
                Shutdown();
                return;
            }

            // Before the log, because it may be about to move the folder the log writes into.
            string? carriedOver = LegacyData.Migrate();
            string? portable    = DataLocation.CarryOverToPortable();

            LogService.Start("NewStart",
                              typeof(App).Assembly.GetName().Version?.ToString() ?? "dev");

            if (carriedOver is not null) LogService.Info(carriedOver);
            if (portable    is not null) LogService.Info(portable);
            LogService.Info(DataLocation.IsPortable
                ? $"Portable mode: data is kept in {DataLocation.Directory}."
                : $"Data is kept in {DataLocation.Directory}.");

            // --repair is for a desktop where Start is already broken and this app is the reason:
            // it gives the shell back everything a previous run took and leaves again, touching
            // nothing else. Nothing below it may run, hooks least of all.
            if (repairOnly)
            {
                RepairShellStartMenu();
                RecoveryService.EndRun();

                // --quiet is the setup's: it runs this after closing a copy that would not go.
                if (!quiet)
                    MessageBox.Show("The built-in Start menu has been handed back.\n\n" +
                                    "Press the Windows key to check it opens.",
                                    "NewStart", MessageBoxButton.OK, MessageBoxImage.Information);
                IsShuttingDown = true;
                Shutdown();
                return;
            }

            _started = true;

            DispatcherUnhandledException += OnDispatcherUnhandledException;

            // Failures off the UI thread would otherwise vanish without trace: an icon extraction
            // on the shell worker, a search continuation, a file watcher callback.
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                LogService.Error("Unhandled exception",
                                 args.ExceptionObject as Exception ?? new Exception(args.ExceptionObject?.ToString()));

                // The process may be about to end; the writer thread will not get another turn.
                if (args.IsTerminating) LogService.Flush();
            };

            TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                LogService.Error("Unobserved task exception", args.Exception);
                args.SetObserved();
            };

            SettingsService.Load();
            LogService.Verbose = SettingsService.Settings.VerboseLogging;

            // The setup writes the Run entry and the uninstaller removes it; the setting follows.
            SettingsService.Settings.StartWithWindows = SettingsService.IsStartWithWindowsRegistered();

            UpdateService.RemoveLeftovers();
            ListenForExitRequest();

            // Asked before anything is claimed, because its whole purpose is to stop this run
            // claiming anything.
            _safeMode = RecoveryService.BeginRun();
            if (_safeMode) _hooksDisabled = true;

            RepairShellStartMenu();
            SettingsService.Changed += (_, _) => ApplySettings();

            IconService.Initialize(Dispatcher);
            ThemeService.Apply(SettingsService.Settings);
            ThemeService.StartListening();

            Launcher = new LaunchService(SettingsService);
            Launcher.LaunchFailed += (_, what) =>
            {
                LogService.Warn($"Launch failed: {what}");
                ShowWarning($"Could not open:\n{what}");
            };

            BuildTrayIcon();

            // Index and window construction both happen before the first key press so that the
            // menu has nothing left to do but fade in.
            _ = AppIndex.RefreshAsync();
            AppIndex.StartWatching();

            Dispatcher.InvokeAsync(CreateMenuWindow, DispatcherPriority.ApplicationIdle);

            ApplyHooks();
            ApplyStartLogo();

            // Only while this run holds the Windows key: that is what a sudden end leaves broken.
            if (!_hooksDisabled) GuardService.Launch();

            StartHealthTimer();

            _checkUpdates = SettingsService.Settings.CheckForUpdates;
            ScheduleUpdateCheck(UpdateFirstCheck);

            if (_safeMode) Dispatcher.InvokeAsync(WarnAboutSafeMode, DispatcherPriority.ApplicationIdle);

            if (openNow)   Dispatcher.InvokeAsync(ShowStartMenu, DispatcherPriority.ApplicationIdle);
            if (openPrefs) Dispatcher.InvokeAsync(OpenSettings,  DispatcherPriority.ApplicationIdle);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            IsShuttingDown = true;

            // --repair and a second copy standing down leave before anything below was set up, and
            // tearing it down regardless would touch state belonging to the copy that is running.
            if (!_started)
            {
                ReleaseSingleInstance();
                LogService.Flush();
                base.OnExit(e);
                return;
            }

            LogService.Info("Shutting down.");

            RecoveryService.EndRun();
            _keyboardHook?.Dispose();

            // Before the watcher goes: whatever it is holding has to go back, or the built-in Start
            // menu stays invisible for the rest of the session — long after this process is gone.
            _startButtonWatcher?.ReleaseHiddenWindows();
            _startButtonWatcher?.Dispose();
            _startLogo?.Dispose();
            _hotKey?.Dispose();
            _trayIcon?.Dispose();
            AppIndex.StopWatching();
            ThemeService.Dispose();
            SettingsService.Dispose();

            _exitRequestWait?.Unregister(null);
            _exitRequest?.Dispose();

            ReleaseSingleInstance();
            LogService.Flush();

            base.OnExit(e);
        }

        // ── Asked to leave ───────────────────────────────────────────────────

        /// <summary>
        /// Set by the setup and the uninstaller, so they can close this copy the way the tray's
        /// Exit does. Killing it instead skips the shutdown that gives the shell back its Start
        /// window, and leaves a desktop with no Start menu at all.
        /// </summary>
        private const string ExitEventName = @"Local\NewStart.Exit";

        private EventWaitHandle?      _exitRequest;
        private RegisteredWaitHandle? _exitRequestWait;

        private void ListenForExitRequest()
        {
            try
            {
                _exitRequest     = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);
                _exitRequestWait = ThreadPool.RegisterWaitForSingleObject(_exitRequest, (_, _) =>
                    Dispatcher.InvokeAsync(() =>
                    {
                        LogService.Info("Asked to exit by the setup.");
                        ExitApp();
                    }), null, Timeout.Infinite, executeOnlyOnce: true);
            }
            catch (Exception ex)
            {
                LogService.Warn($"Could not listen for the setup's exit request: {ex.Message}");
            }
        }

        // ── Single instance ──────────────────────────────────────────────────

        /// <summary>
        /// Passed by <see cref="Restart"/>, so the new process waits for the old one to let go
        /// instead of finding it still running and leaving.
        /// </summary>
        internal const string RestartedSwitch = "--restarted";

        /// <summary>Held by the running copy, and only by it: a guard looks for it to see whether one is.</summary>
        internal const string InstanceMutexName = @"Local\NewStart.SingleInstance";

        private static Mutex? _instanceMutex;
        private static bool   _ownsInstance;

        /// <summary>
        /// Two copies would each install a keyboard hook and a Start button watcher and fight over
        /// every press of the Windows key — the Run entry plus a manual launch is enough to get
        /// there. A restart waits for the outgoing copy, which holds the mutex until it exits.
        /// </summary>
        private static bool ClaimSingleInstance(bool waitForPrevious)
        {
            try
            {
                _instanceMutex = new Mutex(false, InstanceMutexName);
                _ownsInstance  = _instanceMutex.WaitOne(waitForPrevious ? TimeSpan.FromSeconds(10) : TimeSpan.Zero);
            }
            catch (AbandonedMutexException)
            {
                // The previous owner died without releasing it; ownership has passed to us.
                _ownsInstance = true;
            }
            catch
            {
                // A guard that cannot be built must not stop the app starting.
                _ownsInstance = true;
            }

            return _ownsInstance;
        }

        private static void ReleaseSingleInstance()
        {
            try { if (_ownsInstance) _instanceMutex?.ReleaseMutex(); }
            catch { /* exiting anyway */ }

            _ownsInstance = false;
            _instanceMutex?.Dispose();
            _instanceMutex = null;
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            LogService.Error("Unhandled UI exception", e.Exception);

            // A background hiccup must not take down a process the user relies on to reach Start,
            // and neither should a run of them bury the screen in dialogs: after the first few the
            // log is the record.
            e.Handled = true;

            if (++_reportedFaults > MaxReportedFaults) return;

            ShowWarning($"Something went wrong:\n{e.Exception.Message}\n\n" +
                        $"Logged to:\n{LogService.Path}\n\n" +
                        "To send it to us, use Report a bug in the tray menu.");
        }

        // ── Menu window ──────────────────────────────────────────────────────

        private StartMenuWindow CreateMenuWindow()
        {
            if (_startMenu is not null) return _startMenu;

            _startMenu = new StartMenuWindow(AppIndex, SettingsService, ThemeService, Launcher);
            _startMenu.ReadyForInput += (_, _) => _keyboardHook?.ReleaseTypeAhead();
            _startMenu.KeyboardCaptureChanged += (_, capture) => _keyboardHook?.SetTypingCapture(capture);
            _startMenu.Prewarm();
            return _startMenu;
        }

        /// <summary>
        /// The Windows key. Anything typed after it is being held by the keyboard hook: opening
        /// releases it once the search box has the keyboard (<see cref="StartMenuWindow.ReadyForInput"/>),
        /// and anything else releases it now, to whatever has the foreground.
        /// </summary>
        /// <param name="onPrimary">Open on the main display whatever the pointer is over.</param>
        public void ToggleStartMenu(bool onPrimary = false)
        {
            if (InHandover("toggle"))
            {
                _keyboardHook?.ReleaseTypeAhead();
                return;
            }

            var menu = CreateMenuWindow();
            menu.Toggle(onPrimary);

            if (!menu.IsMenuOpen) _keyboardHook?.ReleaseTypeAhead();
        }

        public void ShowStartMenu()
        {
            if (InHandover("show")) return;
            CreateMenuWindow().Open();
        }

        private bool InHandover(string what)
        {
            if (Environment.TickCount64 >= _handoverUntil) return false;

            LogService.Info($"Ignoring {what}: handing over to the built-in Start menu.");
            return true;
        }

        /// <summary>
        /// The taskbar's Start button, which reaches us only as "the shell just tried to open its
        /// own menu". Clicking it while ours is up has already deactivated and dismissed our
        /// window, so a plain Open here would make the button impossible to close with — hence the
        /// grace period, which reads that just-dismissed state as the second half of a toggle.
        /// </summary>
        private void OnStartButtonPressed()
        {
            if (InHandover("start button")) return;

            var menu = CreateMenuWindow();
            bool close = menu.IsMenuOpen || menu.WasJustDismissed;

            LogService.Info($"Start button: {(close ? "closing" : "opening")} the menu.");

            if (close) menu.Dismiss(animated: true, reason: "start button");
            else       menu.Open();
        }

        /// <summary>
        /// The other half of the taskbar's Start button: the click that closes the shell's own
        /// menu rather than opening it.
        /// <para>
        /// Every second click landed there, because hiding the shell's window leaves the shell
        /// believing its menu is still open. That click produced no event this app could hear and
        /// nothing in the log, so it read as a click that simply did nothing — and the way through
        /// it was to click again. This is that click, arriving at last.
        /// </para>
        /// <para>
        /// The watcher only raises this for a click on the taskbar, never for the shell closing
        /// that window of its own accord — which it does readily, including in answer to a click
        /// on a folder or on All apps inside our own menu. Acting on those closed the menu under
        /// the hand of whoever was using it.
        /// </para>
        /// </summary>
        private void OnShellStartClosed()
        {
            if (InHandover("shell closing its menu")) return;

            var menu = CreateMenuWindow();

            if (menu.IsMenuOpen)
            {
                LogService.Info("Start button: closing the menu (the shell put away the one it was holding).");
                menu.Dismiss(animated: true, reason: "start button");
                return;
            }

            // The press on the Start button already closed the menu as a click outside it; the
            // shell putting its window away is that same click arriving by the other route. Opening
            // here made the button reopen the menu it had just closed.
            if (menu.WasJustDismissed)
            {
                LogService.Info("Start button: the click already closed the menu; leaving it closed.");
                return;
            }

            LogService.Info("Start button: opening the menu (the click closed the shell's stale menu).");
            menu.Open();
        }

        // ── Hooks ────────────────────────────────────────────────────────────

        private void ApplyHooks()
        {
            var settings = SettingsService.Settings;

            if (_hooksDisabled)
            {
                RemoveKeyboardHook();
                RemoveStartButtonWatcher();
                _hotKey?.Unregister();
                return;
            }

            if (settings.EnableReplacement) InstallKeyboardHook();
            else                            RemoveKeyboardHook();

            if (settings.EnableReplacement && settings.ReplaceStartButton) InstallStartButtonWatcher();
            else                                                          RemoveStartButtonWatcher();

            ApplyHotkey(settings.Hotkey);
        }

        /// <summary>
        /// The custom hotkey reaches the shell's own Start menu, not ours: with the Windows key
        /// claimed for this menu, there would otherwise be no key left that opens the built-in one.
        /// Deliberately outside the EnableReplacement switch, so it keeps working either way.
        /// </summary>
        private void ApplyHotkey(string? text)
        {
            var wanted = Hotkey.Parse(text);

            _hotKey ??= new HotKeyService();
            _hotKey.Pressed -= OnHotkeyPressed;
            _hotKey.Pressed += OnHotkeyPressed;

            if (_hotKey.Current == wanted) return;

            if (!wanted.IsUsable)
            {
                _hotKey.Unregister();
                return;
            }

            if (!_hotKey.Register(wanted))
                ShowWarning($"The shortcut {wanted} is already taken by another app.\n\n" +
                            "Pick a different combination in Settings.");
        }

        private void InstallKeyboardHook()
        {
            if (_keyboardHook is not null) return;

            try
            {
                _keyboardHook = new KeyboardHook();

                // Raised on the hook's own thread, which blocks all system input while it runs:
                // hand off asynchronously so a busy UI thread can never stall the keyboard.
                _keyboardHook.StartRequested      += (_, _) => Dispatcher.InvokeAsync(() => ToggleStartMenu(onPrimary: true));
                _keyboardHook.ShellStartRequested += (_, _) => Dispatcher.InvokeAsync(ShowWindowsStart);
                _keyboardHook.KeyCaptured         += (vk, text, shift) =>
                    Dispatcher.InvokeAsync(() => _startMenu?.ApplyCapturedKey(vk, text, shift), DispatcherPriority.Input);
                _keyboardHook.Install();
                LogService.Info("Keyboard hook installed.");
            }
            catch (Exception ex)
            {
                LogService.Error("Keyboard hook install", ex);
                _keyboardHook = null;
                ShowWarning($"Could not install the keyboard hook:\n{ex.Message}\n\n" +
                            "The Windows key will keep opening the built-in Start menu.");
            }
        }

        private void RemoveKeyboardHook()
        {
            _keyboardHook?.Dispose();
            _keyboardHook = null;
        }

        private void InstallStartButtonWatcher()
        {
            if (_startButtonWatcher is not null) return;

            try
            {
                _startButtonWatcher = new StartButtonWatcher();
                _startButtonWatcher.StartRequested  += (_, _) => Dispatcher.InvokeAsync(OnStartButtonPressed);
                _startButtonWatcher.ShellStartClosed += (_, _) => Dispatcher.InvokeAsync(OnShellStartClosed);
                _startButtonWatcher.Install();
                LogService.Info("Start button watcher installed.");
            }
            catch (Exception ex)
            {
                LogService.Error("Start button watcher install", ex);
                _startButtonWatcher = null; // clicking Start falls back to the shell's own menu
            }

            try
            {
                _startRightClick = new StartButtonRightClick();
                _startRightClick.RightClicked += (_, _) =>
                    Dispatcher.InvokeAsync(() => CreateMenuWindow().ShowWinXMenu(fromTaskbar: true));
                _startRightClick.DragHovered += (_, _) => Dispatcher.InvokeAsync(() =>
                {
                    if (InHandover("drag onto start")) return;
                    LogService.Info("Something dragged onto the Start button; opening the menu to take it.");
                    CreateMenuWindow().Open();
                });
                _startRightClick.Install();
                LogService.Info("Start button right-click hook installed.");
            }
            catch (Exception ex)
            {
                LogService.Error("Start button right-click hook install", ex);
                _startRightClick?.Dispose();
                _startRightClick = null; // right-clicking Start falls back to the shell's Win+X menu
            }
        }

        private void RemoveStartButtonWatcher()
        {
            _startButtonWatcher?.Dispose();
            _startButtonWatcher = null;
            _startRightClick?.Dispose();
            _startRightClick = null;
        }

        /// <summary>
        /// Puts the chosen logo on the taskbar's Start button, or takes it off again. Separate from
        /// the hooks: it is only a picture, and works whichever menu the button opens.
        /// </summary>
        private void ApplyStartLogo()
        {
            var style = SettingsService.Settings.StartLogo;

            if (_safeMode || style == StartLogoStyle.Windows)
            {
                _startLogo?.Dispose();
                _startLogo = null;
                return;
            }

            try
            {
                if (_startLogo is null) _startLogo = new StartButtonLogo(style);
                else                    _startLogo.Style = style;
            }
            catch (Exception ex)
            {
                LogService.Error("Start button logo", ex);
                _startLogo = null; // the button keeps the Windows logo
            }
        }

        private void OnHotkeyPressed(object? sender, EventArgs e)
        {
            LogService.Info("Custom hotkey pressed.");
            ShowWindowsStart();
        }

        /// <summary>
        /// Hands the desktop back to the shell's own Start menu for one opening: everything taken
        /// from the shell goes back, the watcher stands down, and then the taskbar is asked for its
        /// menu the way its own Start button asks.
        /// <para>
        /// Giving the windows back comes first and is the part that matters. Suppressing the shell's
        /// menu means clearing WS_VISIBLE on a window the shell owns and reuses all session; ask for
        /// Start while still holding one and the shell does everything right — uncloaks it, hands it
        /// the foreground — onto a window that cannot paint. From the desk that is Start not opening
        /// at all, which is what it looked like for as long as this was wrong.
        /// </para>
        /// </summary>
        public void ShowWindowsStart()
        {
            LogService.Info("Opening the built-in Start menu.");

            _handoverUntil = Environment.TickCount64 + HandoverGraceMs;

            _startButtonWatcher?.Suspend(TimeSpan.FromSeconds(3));   // gives back what it holds
            _startMenu?.Dismiss(animated: false, reason: "handing over to Windows Start");

            var timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = HandoverDelay };

            timer.Tick += (_, _) =>
            {
                timer.Stop();

                LogService.Info($"Handing over; foreground is {NativeMethods.DescribeForegroundWindow()}.");

                // Dismissing our own window can let one more opening through before the watcher
                // notices it is suspended, so this is checked once more rather than assumed.
                _startButtonWatcher?.ReleaseHiddenWindows();

                if (_startButtonWatcher?.TryFocusOpenShellStart() == true)
                {
                    // Already open behind ours — asking again would be asking it to close.
                    LogService.Info("The shell's Start menu was open behind ours; brought it forward.");
                }
                else
                {
                    LogService.Info($"Asked the shell for Start via {NativeMethods.OpenShellStart()}.");
                }

                ReportForegroundAfter(TimeSpan.FromMilliseconds(700));
            };

            timer.Start();
        }

        /// <summary>
        /// Undoes anything a previous run left behind before this one adds to it.
        /// <para>
        /// The shell's Start window survives this process. A run that ended without tidying up —
        /// a crash, Task Manager, a debugger stopped mid-session — leaves it hidden, and every run
        /// after that inherits a desktop where the built-in Start menu opens and shows nothing.
        /// Reinstalling would not fix it; logging out was the only cure. This is the cure.
        /// </para>
        /// </summary>
        private static void RepairShellStartMenu()
        {
            int restored = ShellStartWindows.RestoreOrphans();

            if (restored > 0)
                LogService.Warn($"Repaired {restored} shell Start window(s) a previous run left hidden.");
        }

        /// <summary>Records what ended up in front, once the shell has had time to react.</summary>
        private void ReportForegroundAfter(TimeSpan delay)
        {
            var probe = new DispatcherTimer(DispatcherPriority.Background) { Interval = delay };

            probe.Tick += (_, _) =>
            {
                probe.Stop();

                LogService.Info($"After handover, foreground is {NativeMethods.DescribeForegroundWindow()}.");
                LogService.Info($"Shell Start windows: {_startButtonWatcher?.DescribeShellWindows() ?? "watcher off"}.");
            };

            probe.Start();
        }

        /// <summary>Re-applies everything that a settings change can affect.</summary>
        public void ApplySettings()
        {
            LogService.Verbose = SettingsService.Settings.VerboseLogging;
            ThemeService.Apply(SettingsService.Settings);
            ApplyHooks();
            ApplyStartLogo();

            if (_checkUpdates != SettingsService.Settings.CheckForUpdates)
            {
                _checkUpdates = SettingsService.Settings.CheckForUpdates;
                ScheduleUpdateCheck(UpdateFirstCheck);
            }
        }

        // ── Recovery ─────────────────────────────────────────────────────────

        /// <summary>
        /// Strikes this run off the failure count once it has lasted long enough to be worth
        /// trusting. Until it fires, the run still counts as one that did not survive.
        /// </summary>
        private static void StartHealthTimer()
        {
            var timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = RecoveryService.HealthyAfter
            };

            timer.Tick += (_, _) =>
            {
                timer.Stop();
                RecoveryService.MarkHealthy();
            };

            timer.Start();
        }

        private void WarnAboutSafeMode() =>
            MessageBox.Show(
                "NewStart stopped twice in a row shortly after starting, so this time it " +
                "has left the Windows key alone — pressing it opens the built-in Start menu.\n\n" +
                "Nothing is intercepted until you restart the app from the tray icon. If this " +
                "keeps happening, turn off \"Start with Windows\" in Settings.\n\n" +
                $"Details are in:\n{LogService.Path}",
                "NewStart — safe mode", MessageBoxButton.OK, MessageBoxImage.Warning);

        // ── Tray icon ────────────────────────────────────────────────────────

        /// <summary>The saved profiles, read afresh each time the submenu opens, the active one ticked.</summary>
        private WinForms.ToolStripMenuItem BuildProfilesMenu()
        {
            var profiles = new WinForms.ToolStripMenuItem("Profiles");
            profiles.DropDownItems.Add(new WinForms.ToolStripMenuItem("No profiles saved") { Enabled = false });

            profiles.DropDownOpening += (_, _) =>
            {
                profiles.DropDownItems.Clear();

                var names = SettingsService.ListProfiles();
                if (names.Count == 0)
                    profiles.DropDownItems.Add(new WinForms.ToolStripMenuItem("No profiles saved") { Enabled = false });

                foreach (var name in names)
                {
                    var item = new WinForms.ToolStripMenuItem(name)
                    {
                        Checked = string.Equals(name, SettingsService.Settings.ActiveProfile, StringComparison.OrdinalIgnoreCase),
                    };
                    item.Click += (_, _) =>
                    {
                        if (item.Checked && SettingsService.MatchesProfile(name)) return;

                        // Switching replaces the pins too, so say so when what is here now is not kept anywhere.
                        if (!names.Any(SettingsService.MatchesProfile) &&
                            MessageBox.Show($"Your current settings and pins are not saved in a profile. Switch to {name} anyway?",
                                            "NewStart", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                            return;

                        if (!SettingsService.SwitchToProfile(name, out string error)) ShowWarning(error);
                    };
                    profiles.DropDownItems.Add(item);
                }
            };

            return profiles;
        }

        private void BuildTrayIcon()
        {
            var menu = new WinForms.ContextMenuStrip();

            // Shown only once a newer release is known.
            _updateItem = new WinForms.ToolStripMenuItem("Update") { Visible = false };
            _updateItem.Click += (_, _) => ApplyUpdate();
            _updateSeparator = new WinForms.ToolStripSeparator { Visible = false };
            menu.Items.Add(_updateItem);
            menu.Items.Add(_updateSeparator);

            menu.Items.Add("Open Start menu",   null, (_, _) => ShowStartMenu());
            menu.Items.Add("Windows Start menu", null, (_, _) => ShowWindowsStart());
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add("Settings",        null, (_, _) => OpenSettings());
            menu.Items.Add(BuildProfilesMenu());
            menu.Items.Add("Refresh app list", null, (_, _) => AppIndex.RefreshAsync());
            menu.Items.Add("Open log",         null, (_, _) => OpenLog());
            menu.Items.Add("Report a bug",     null, (_, _) => OpenBugReport());
            menu.Items.Add("Check for updates", null, (_, _) => _ = CheckForUpdatesAsync(asked: true));
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add("Restart",         null, (_, _) => Restart());
            menu.Items.Add("Exit",            null, (_, _) => ExitApp());

            _trayIcon = new WinForms.NotifyIcon
            {
                Icon             = TrayIcon(),
                Text             = "NewStart",
                Visible          = true,
                ContextMenuStrip = menu,
            };

            _trayIcon.BalloonTipClicked += (_, _) => { if (_update is not null) ApplyUpdate(); };

            _trayIcon.MouseClick += (_, args) =>
            {
                if (args.Button == WinForms.MouseButtons.Left) Dispatcher.InvokeAsync(() => ToggleStartMenu());
            };
        }

        /// <summary>
        /// The app icon at whatever size this machine's notification area asks for.
        /// <para>
        /// Read from the WPF resource rather than from a file beside the exe, because after a
        /// single-file publish there is no file beside the exe to read. Asking for the small icon
        /// size picks the 16px drawing out of the .ico instead of squashing the 256px one, which
        /// is the difference between a legible tray icon and a smudge.
        /// </para>
        /// </summary>
        private static Icon TrayIcon()
        {
            try
            {
                var uri    = new Uri("pack://application:,,,/Resources/NewStart.ico");
                using var stream = GetResourceStream(uri)?.Stream;

                if (stream is not null)
                    return new Icon(stream, WinForms.SystemInformation.SmallIconSize);
            }
            catch (Exception ex)
            {
                LogService.Warn($"Could not load the tray icon: {ex.Message}");
            }

            return SystemIcons.Application;
        }

        // ── Updates ──────────────────────────────────────────────────────────

        private static readonly TimeSpan UpdateFirstCheck = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan UpdateEvery      = TimeSpan.FromHours(24);
        private static readonly TimeSpan UpdateRetry      = TimeSpan.FromHours(1);

        private WinForms.ToolStripMenuItem?  _updateItem;
        private WinForms.ToolStripSeparator? _updateSeparator;
        private DispatcherTimer?             _updateTimer;
        private UpdateService.Release?       _update;          // a newer release, once one is known
        private bool                         _updateBusy;      // checking or installing
        private string?                      _updateNotified;  // version already announced
        private bool                         _checkUpdates;

        /// <summary>The next automatic check, or none when automatic checks are off.</summary>
        private void ScheduleUpdateCheck(TimeSpan delay)
        {
            if (_updateTimer is null)
            {
                _updateTimer = new DispatcherTimer(DispatcherPriority.Background);
                _updateTimer.Tick += (_, _) =>
                {
                    _updateTimer.Stop();
                    if (_updateBusy) ScheduleUpdateCheck(UpdateRetry);
                    else             _ = CheckForUpdatesAsync(asked: false);
                };
            }

            _updateTimer.Stop();
            if (!SettingsService.Settings.CheckForUpdates) return;

            _updateTimer.Interval = delay;
            _updateTimer.Start();
        }

        /// <param name="asked">The user wants to hear the outcome, whatever it is.</param>
        public async Task CheckForUpdatesAsync(bool asked)
        {
            if (_updateBusy)
            {
                if (asked) ShowInfo("NewStart is already checking for or installing an update.");
                return;
            }

            _updateBusy = true;
            UpdateService.Release? release;

            try
            {
                release = await UpdateService.CheckAsync();
            }
            catch (Exception ex)
            {
                _updateBusy = false;
                LogService.Warn($"Update check failed: {ex.GetType().Name}: {ex.Message}");

                // Offline or GitHub unreachable: try again sooner than usual.
                ScheduleUpdateCheck(UpdateRetry);
                if (asked) ShowWarning($"Couldn't check for updates.\n\n{ex.Message}");
                return;
            }

            _updateBusy = false;
            ScheduleUpdateCheck(UpdateEvery);

            _update = release;
            RefreshUpdateItem();

            string current = UpdateService.CurrentVersion.ToString(3);

            if (release is null)
            {
                LogService.Info($"Update check: {current} is the latest.");
                if (asked) ShowInfo($"NewStart is up to date (version {current}).");
                return;
            }

            LogService.Info($"Update check: {release.Version} is available (this is {current}).");

            if (asked)
            {
                string what = UpdateService.CanInstall(release)
                    ? "Install it now? NewStart restarts by itself."
                    : "Open the download page?";

                if (MessageBox.Show($"NewStart {release.Version} is available (you have {current}).\n\n{what}",
                                    "NewStart", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                    ApplyUpdate();
            }
            else if (_updateNotified != release.Version)
            {
                _updateNotified = release.Version;
                _trayIcon?.ShowBalloonTip(10_000, "NewStart update",
                    $"Version {release.Version} is available. Click here, or use the tray menu, to get it.",
                    WinForms.ToolTipIcon.Info);
            }
        }

        private void RefreshUpdateItem()
        {
            if (_updateItem is null || _updateSeparator is null) return;

            _updateItem.Visible = _updateSeparator.Visible = _update is not null;
            if (_update is not null)
                _updateItem.Text = $"{(UpdateService.CanInstall(_update) ? "Update to" : "Download")} NewStart {_update.Version}…";
        }

        /// <summary>
        /// Installs the known update — or, for a copy that cannot update itself, opens the
        /// release page. The download is checked before anything is replaced; this copy then
        /// exits and the new version (or the setup that installs it) takes over.
        /// </summary>
        public async void ApplyUpdate()
        {
            var release = _update;
            if (release is null || _updateBusy) return;

            if (!UpdateService.CanInstall(release))
            {
                OpenInBrowser(release.Page);
                return;
            }

            _updateBusy = true;
            if (_updateItem is not null) _updateItem.Enabled = false;
            _trayIcon?.ShowBalloonTip(5_000, "NewStart update", $"Downloading version {release.Version}…", WinForms.ToolTipIcon.Info);

            try
            {
                var handover = await UpdateService.PrepareAsync(release);
                LogService.Info($"Update to {release.Version} ready; handing over to {handover.Program}.");

                // The setup waits for this copy to exit before it installs; the new exe waits for
                // the single-instance claim to be let go, as after a restart.
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(handover.Program, handover.Arguments)
                {
                    UseShellExecute = true,
                });

                ExitApp();
            }
            catch (Exception ex)
            {
                _updateBusy = false;
                if (_updateItem is not null) _updateItem.Enabled = true;

                LogService.Error("Installing an update", ex);
                ShowWarning($"NewStart couldn't install the update: {ex.Message}\n\n" +
                            $"You can download it from {UpdateService.ReleasePage}");
            }
        }

        private static void OpenInBrowser(string url)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                LogService.Warn($"Could not open {url}: {ex.Message}");
            }
        }


        // ── Actions ──────────────────────────────────────────────────────────

        public void OpenSettings()
        {
            if (_settingsWindow is null || !_settingsWindow.IsLoaded)
                _settingsWindow = new SettingsWindow();

            _settingsWindow.Show();
            _settingsWindow.Activate();
        }

        public void OpenBugReport() => BugReportWindow.ShowOrActivate();

        /// <summary>The settings and run state that matter when reading a bug report.</summary>
        internal string DescribeForReport()
        {
            var s = SettingsService.Settings;
            string hooks = _safeMode ? "off (safe mode)"
                         : _hooksDisabled ? "off (--no-hook)"
                         : _keyboardHook is not null ? "on" : "not installed";

            return $"Windows key hook: {hooks}; Start button watcher: {(_startButtonWatcher is not null ? "on" : "off")}\n" +
                   $"Replace Start: {s.EnableReplacement}; replace Start button: {s.ReplaceStartButton}; Start logo: {s.StartLogo}; " +
                   $"style: {s.MenuStyle}; theme: {s.Theme}; backdrop: {s.Backdrop}; detailed logging: {s.VerboseLogging}";
        }

        internal void OpenLog()
        {
            string target = File.Exists(LogService.Path) ? LogService.Path : LogService.Directory;
            if (string.IsNullOrEmpty(target))
            {
                ShowWarning("No log file has been written yet.");
                return;
            }

            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target)
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                LogService.Error("Open log", ex);
                ShowWarning($"Could not open the log:\n{target}");
            }
        }

        private void Restart()
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, RestartedSwitch)
                    {
                        UseShellExecute = true
                    });
                }
                catch { /* fall through to a plain exit */ }
            }

            ExitApp();
        }

        private void ExitApp()
        {
            IsShuttingDown = true;
            Shutdown();
        }

        private static void ShowInfo(string message) =>
            MessageBox.Show(message, "NewStart", MessageBoxButton.OK, MessageBoxImage.Information);

        private static void ShowWarning(string message) =>
            MessageBox.Show(message, "NewStart", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
