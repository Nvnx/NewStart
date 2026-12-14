using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using NewStart.Controls;
using NewStart.Effects;
using NewStart.Interop;
using NewStart.Models;
using NewStart.Services;

namespace NewStart
{
    public partial class StartMenuWindow : Window
    {
        private enum View { Pinned, AllApps, Search }
        private enum State { Hidden, Opening, Open, Closing }

        // Design size in device-independent units; the physical size is derived per monitor.
        /// <summary>
        /// Wide enough for exactly <see cref="AppSettings.PinnedColumns"/> tiles a row and no more.
        /// The allowance covers the pinned scroller's margins, the overlay scrollbar, and each
        /// group's drop zone border and padding; anything over that would let one more tile wrap
        /// up onto the row.
        /// </summary>
        private double MenuWidthDip => Settings.PinnedColumns * TileSize + WidthAllowanceDip +
                                       (RecommendedBeside ? SideColumnDip : 0);

        private const double WidthAllowanceDip = 58;

        private const double MinHeightDip  = 320;

        /// <summary>Compact has no header over its pins, so it can sit snugly on a single row of them.</summary>
        private const double CompactMinHeightDip = 220;

        private double FloorHeightDip => IsCompact ? CompactMinHeightDip : MinHeightDip;
        private const double DefaultMaxHeightDip = 700;

        /// <summary>The tallest the menu gets on its own; taller still when it has been dragged taller.</summary>
        private double MaxHeightDip => Math.Max(DefaultMaxHeightDip, Settings.MenuHeight);
        private const double TaskbarGapDip = 10;

        private const int TileSize    = 86;
        private const int DefaultPins = 18;

        /// <summary>Clipboard format naming a tile being dragged inside the pinned grid.</summary>

        /// <summary>
        /// Fraction of a tile's width at each edge that keeps reordering rather than merging into
        /// a folder, so the two gestures never fight over the same pixels.
        /// </summary>
        private const double MergeEdge = 0.25;

        /// <summary>
        /// How long after opening the menu refuses to be dismissed by losing activation. Clicking
        /// the taskbar's Start button hands the foreground back to the shell a frame or two after
        /// our window comes up, and a menu that closed on its own opening frame would be unusable.
        /// </summary>
        private const long ActivationGraceMs = 500;

        /// <summary>
        /// How long a just-dismissed menu still reads as open to the Start button, so clicking it
        /// while the menu is up closes the menu instead of immediately reopening it.
        /// </summary>
        private const long DismissGraceMs = 450;

        // ── Services ─────────────────────────────────────────────────────────
        private readonly AppIndexService     _index;
        private readonly RecentFilesService  _recent = new();
        private readonly WindowsSearchService _fileSearch = new();

        /// <summary>File names under the user's folders, in memory, for results on the keystroke.</summary>
        private readonly FileNameIndex _fileIndex = new();
        private readonly LaunchService       _launcher;
        private readonly SettingsService     _settingsService;
        private readonly ThemeService        _theme;

        // ── Search ───────────────────────────────────────────────────────────
        private readonly BulkObservableCollection<SearchResultItem> _searchResults = new();
        private readonly DispatcherTimer _searchDebounce;
        private CancellationTokenSource? _searchCts;
        private int  _searchGeneration;
        private int  _localResultCount;

        // ── View state ───────────────────────────────────────────────────────
        private View  _view      = View.Pinned;
        private View  _lastNonSearchView = View.Pinned;
        private State _state     = State.Hidden;
        private bool  _prewarmed;
        private bool  _pinnedDirty = true;
        private IntPtr _hwnd = IntPtr.Zero;

        /// <summary>The monitor the menu opened on; zero while it is hidden.</summary>
        private IntPtr _placementMonitor;

        // ── Pinned grid ──────────────────────────────────────────────────────

        /// <summary>One group's tiles, the settings they came from, and its drop target.</summary>
        private sealed record GroupPanel(TileGrid Wrap, PinnedGroup Data, Border Zone, TextBlock Empty);

        private readonly List<GroupPanel> _groupPanels = new();
        private Button? _draggedTile;
        private Point   _dragOrigin;
        private Button? _mergeTarget;
        private Border? _dropZone;
        private Button? _openFolderTile;

        // ── Activation ───────────────────────────────────────────────────────
        private readonly DispatcherTimer _foregroundNudge;
        private long _openedAt;
        private long _dismissedAt;

        private readonly Hooks.OutsideClickWatcher _outsideClicks = new();

        /// <summary>Non-zero while a drag, popup or context menu may legitimately steal focus.</summary>
        private int  _deactivateGuard;
        private bool _focusLostWhileGuarded;

        private AppSettings Settings => _settingsService.Settings;

        // ─────────────────────────────────────────────────────────────────────
        public StartMenuWindow(AppIndexService index, SettingsService settings,
                               ThemeService theme, LaunchService launcher)
        {
            _index           = index;
            _settingsService = settings;
            _theme           = theme;
            _launcher        = launcher;

            InitializeComponent();

            // A press anywhere in the menu but the power button puts the tray away, as a click
            // anywhere else on the desktop puts the whole menu away.
            PreviewMouseDown += (_, e) =>
            {
                if (IsPowerTrayOpen && !IsWithin(e.OriginalSource, PowerButton)) ClosePowerTray();
            };

            _ticker = new VBlankTicker(Dispatcher, OnVBlank);
            _blur   = new MotionBlur(MenuContent);

            SearchResultsList.ItemsSource = _searchResults;

            _searchDebounce = new DispatcherTimer(DispatcherPriority.Input)
            {
                Interval = TimeSpan.FromMilliseconds(180)
            };
            _searchDebounce.Tick += SearchDebounce_Tick;

            _index.Changed           += OnIndexChanged;
            _settingsService.Changed += OnSettingsChanged;

            // Not straight away: start-up has the app index, icons and hooks to see to first.
            _fileIndex.SetEnabled(Settings.IndexFileNames, TimeSpan.FromSeconds(20));
            Closed += (_, _) => _fileIndex.Dispose();
            _theme.Changed += (_, _) => Dispatcher.InvokeAsync(ApplyWindowComposition);

            // The shell can take the foreground back moments after we open — most visibly when the
            // menu was summoned by the taskbar's Start button, whose click the taskbar is still
            // processing. One nudge once the dust settles is enough to keep the menu usable.
            _foregroundNudge = new DispatcherTimer(DispatcherPriority.Input)
            {
                Interval = TimeSpan.FromMilliseconds(140)
            };
            _foregroundNudge.Tick += (_, _) =>
            {
                _foregroundNudge.Stop();
                ReassertForeground();
            };

            Deactivated += (_, _) => OnWindowDeactivated();

            // However the menu comes to be active — opening, the foreground nudge, a context menu
            // closing — it should be ready to type into. Being active with the keyboard nowhere was
            // the menu that ignored typing until the search box was clicked.
            Activated += (_, _) =>
            {
                if (IsMenuOpen && HoldsForeground) SetKeyboardCapture(false);
                if (IsMenuOpen && !IsKeyboardFocusWithin) FocusSearchBox();
            };

            _outsideClicks.ButtonPressed += (_, point) => Dispatcher.InvokeAsync(() => OnMouseButtonAnywhere(point));

            PopulateUserTile();
            ApplyLayoutMode();
        }

        // ── Window plumbing ──────────────────────────────────────────────────

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);

            _hwnd = new WindowInteropHelper(this).Handle;

            EnsureWindowStyles();
            ApplyWindowComposition();
        }

        /// <summary>
        /// Puts the window's styles back the way the menu needs them, and does nothing at all when
        /// they are already right.
        /// <para>
        /// Checked before every open rather than set once at start-up: WPF owns these bits too and
        /// rewrites them from its own view of the window whenever something it tracks changes, and
        /// a silently reverted style here is not a crash but a menu that looks subtly wrong — square
        /// corners, or a stray entry in Alt+Tab — for the rest of the session.
        /// </para>
        /// <para>
        /// WS_THICKFRAME is the load-bearing one. DWM gives a window that cannot be resized its
        /// <em>small</em> corner radius, so without it the menu comes out with 4px corners against
        /// the 8px of every other Windows 11 surface. Nothing can actually resize the window:
        /// WindowChrome's ResizeBorderThickness is zero, so no edge ever hit-tests as a grip, and
        /// WS_SYSMENU is gone along with the keyboard route to Size.
        /// </para>
        /// </summary>
        private void EnsureWindowStyles()
        {
            if (_hwnd == IntPtr.Zero) return;

            int style   = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_STYLE);
            int exStyle = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);

            // A real frame is what makes DWM composite a backdrop behind the window at all, but the
            // caption buttons that frame implies have to go or a close button floats over the menu.
            int wantStyle = (style & ~(NativeMethods.WS_SYSMENU |
                                       NativeMethods.WS_MINIMIZEBOX |
                                       NativeMethods.WS_MAXIMIZEBOX))
                          | NativeMethods.WS_THICKFRAME;

            // Out of Alt+Tab and off the taskbar.
            int wantEx = (exStyle | NativeMethods.WS_EX_TOOLWINDOW)
                       & ~NativeMethods.WS_EX_APPWINDOW;

            if (style == wantStyle && exStyle == wantEx) return;

            if (style   != wantStyle) NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_STYLE,   wantStyle);
            if (exStyle != wantEx)    NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, wantEx);

            NativeMethods.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE |
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE |
                NativeMethods.SWP_FRAMECHANGED);

            LogService.Debug("Window styles re-applied.");
        }

        /// <summary>
        /// Asks DWM for the rounded, translucent frame. If the backdrop is refused — Windows 10, or
        /// composition disabled — the theme falls back to an opaque tint so the menu is still legible.
        /// </summary>
        private void ApplyWindowComposition()
        {
            if (_hwnd == IntPtr.Zero) return;

            int dark = _theme.IsDark ? 1 : 0;
            NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

            // Corners are settled further down, once we know whether there is a backdrop.

            bool granted = false;

            if (_theme.WantsBackdrop && NativeMethods.DwmIsCompositionEnabled(out bool composed) == 0 && composed)
            {
                int backdrop = Settings.Backdrop == BackdropMode.Mica
                    ? NativeMethods.DWMSBT_MAINWINDOW
                    : NativeMethods.DWMSBT_TRANSIENTWINDOW;

                granted = NativeMethods.DwmSetWindowAttribute(
                    _hwnd, NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int)) == 0;
            }

            if (HwndSource.FromHwnd(_hwnd)?.CompositionTarget is { } target)
                target.BackgroundColor = Colors.Transparent;

            _theme.SetBackdropAvailable(granted);

            // The two are one decision, not two.
            //
            // A system backdrop is composited by DWM behind the window frame and takes no notice of
            // a window region: shape the window with one and the glass stays square underneath,
            // showing through the corner the shape just cut. (Verified — a 60px region returned
            // success and changed nothing but where WPF stopped painting.) So a window with a
            // backdrop gets DWM's own rounding, which is smooth and even but is one radius on all
            // four corners; a window without one can be cut to whatever shape we like, at the cost
            // of the hard edge a region always gives.
            //
            // The accent-policy blur (SetWindowCompositionAttribute) was tried as a way round this,
            // alone and with a matching DwmEnableBlurBehindWindow region: both drew their blur square
            // behind the cut corners on Windows 11, exactly as the system backdrop does.
            _shapeCorners = !granted;

            // A hairline round the glass, as every shell flyout has. Not on a hand-cut window: DWM
            // draws it round the rectangle, which the region would clip into broken corners.
            uint border = granted ? _theme.WindowBorderColorRef : NativeMethods.DWMWA_COLOR_NONE;
            NativeMethods.DwmSetWindowAttributeU(_hwnd, NativeMethods.DWMWA_BORDER_COLOR, ref border, sizeof(uint));

            int corner = granted ? NativeMethods.DWMWCP_ROUND : NativeMethods.DWMWCP_DONOTROUND;
            NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

            RootBorder.CornerRadius = _shapeCorners
                ? new CornerRadius(TopCornerDip, TopCornerDip, BottomCornerDip, BottomCornerDip)
                : new CornerRadius(8);

            ApplyCornerShape();

            _allAppsFlyout?.ApplyComposition(_theme.IsDark, granted ? Settings.Backdrop : BackdropMode.Solid, _theme.WindowBorderColorRef);
            _powerTray?.ApplyComposition(_theme.IsDark, granted ? Settings.Backdrop : BackdropMode.Solid, _theme.WindowBorderColorRef);
        }

        /// <summary>True while this window is cut to shape by hand rather than rounded by DWM.</summary>
        private bool _shapeCorners;

        /// <summary>True while a window region is set, so clearing one is only done when needed.</summary>
        private bool _regionApplied;

        // Rounded across the top, barely turned along the bottom, where the menu sits over the
        // taskbar. In DIPs; scaled to the monitor before the region is cut.
        private const double TopCornerDip    = 12;
        private const double BottomCornerDip = 4;

        /// <summary>
        /// Cuts the window to shape: a wide radius across the top, a slight one along the bottom.
        /// Clears any shape again when DWM has taken the rounding back over.
        /// <para>
        /// It has to be the window and not the content. Rounding <c>RootBorder</c> alone stops WPF
        /// painting into the corner but leaves the window itself square there, so the corner fills
        /// with whatever sits behind the border — which is why this and the backdrop cannot both be
        /// had. <c>RootBorder</c> is given the matching radii anyway, so the tint ends on the same
        /// curve the region cuts instead of being sheared off mid-colour.
        /// </para>
        /// <para>
        /// A region is a hard yes-or-no per pixel, so these curves are stepped where DWM's were
        /// smooth. That is the whole of the cost and it is not fixable from here: nothing short of
        /// per-pixel window alpha, which in WPF means <c>AllowsTransparency</c> and software
        /// rendering for the entire menu, can anti-alias the edge of a window.
        /// </para>
        /// </summary>
        private void ApplyCornerShape()
        {
            if (_hwnd == IntPtr.Zero) return;

            if (!_shapeCorners)
            {
                // Only when there is a region to clear. This runs on every placement, and during the
                // All apps expansion that is every frame: clearing a region that is not there still
                // forced a full redraw of the window and its backdrop each time, which was much of
                // what made the growth stutter.
                if (_regionApplied) NativeMethods.SetWindowRgn(_hwnd, IntPtr.Zero, true);
                _regionApplied = false;
                return;
            }

            if (!NativeMethods.GetWindowRect(_hwnd, out var rect)) return;

            int width  = rect.Right  - rect.Left;
            int height = rect.Bottom - rect.Top;
            if (width <= 0 || height <= 0) return;

            double scale  = MonitorScale(_placementMonitor != IntPtr.Zero ? _placementMonitor : CurrentMonitor());
            int    top    = (int)Math.Round(TopCornerDip    * scale);
            int    bottom = (int)Math.Round(BottomCornerDip * scale);

            // CreateRoundRectRgn's right and bottom edges are exclusive.
            int w = width  + 1;
            int h = height + 1;

            IntPtr rounded = IntPtr.Zero, squarer = IntPtr.Zero;
            IntPtr clipTop = IntPtr.Zero, clipBottom = IntPtr.Zero;

            try
            {
                // One region per radius, each clipped to the half it governs, then unioned: the top
                // half of a wide round-rect above the bottom half of a tight one.
                rounded = NativeMethods.CreateRoundRectRgn(0, 0, w, h, top    * 2, top    * 2);
                squarer = NativeMethods.CreateRoundRectRgn(0, 0, w, h, bottom * 2, bottom * 2);
                if (rounded == IntPtr.Zero || squarer == IntPtr.Zero) return;

                int split = height / 2;

                clipTop    = NativeMethods.CreateRectRgn(0, 0,     w, split);
                clipBottom = NativeMethods.CreateRectRgn(0, split, w, h);
                if (clipTop == IntPtr.Zero || clipBottom == IntPtr.Zero) return;

                NativeMethods.CombineRgn(rounded, rounded, clipTop,    NativeMethods.RGN_AND);
                NativeMethods.CombineRgn(squarer, squarer, clipBottom, NativeMethods.RGN_AND);
                NativeMethods.CombineRgn(rounded, rounded, squarer,    NativeMethods.RGN_OR);

                // Handed to the window, which owns it from here and frees whatever it held before.
                if (NativeMethods.SetWindowRgn(_hwnd, rounded, false) != 0)
                {
                    rounded        = IntPtr.Zero;
                    _regionApplied = true;
                }
            }
            finally
            {
                if (rounded    != IntPtr.Zero) NativeMethods.DeleteObject(rounded);
                if (squarer    != IntPtr.Zero) NativeMethods.DeleteObject(squarer);
                if (clipTop    != IntPtr.Zero) NativeMethods.DeleteObject(clipTop);
                if (clipBottom != IntPtr.Zero) NativeMethods.DeleteObject(clipBottom);
            }
        }

        /// <summary>
        /// Realises the window handle and walks the visual tree through a full layout pass at
        /// start-up, so the first Windows key press pays for none of it.
        /// <para>
        /// Deliberately without showing the window. Parking it off-screen to force a render pass
        /// leaves it on no monitor at all, and content laid out in that state — the pinned grid
        /// inside its ScrollViewer in particular — never paints again once the window is moved
        /// somewhere real. Creating the handle and running layout gets the expensive work done
        /// (JIT, template expansion, resource resolution) without that hazard.
        /// </para>
        /// </summary>
        public void Prewarm()
        {
            if (_prewarmed) return;
            _prewarmed = true;

            new WindowInteropHelper(this).EnsureHandle();

            RootBorder.Opacity = 0;
            RootBorder.Measure(new Size(MenuWidthDip, MaxHeightDip));
            RootBorder.Arrange(new Rect(0, 0, MenuWidthDip, MaxHeightDip));
            UpdateLayout();

            // The index can finish before this window exists, in which case its Changed event went by
            // unheard and All apps had nothing bound to it at all.
            if (_index.IsLoaded && AllAppsList.ItemsSource is null) BindAllAppsList();

            ShowActivated = true;

            MotionBlur.Prepare();

            _ = RefreshRecommended();

            if (_index.IsLoaded) ScheduleWarmUp();
        }

        private DispatcherTimer? _warmUpTimer;

        /// <summary>A warm-up a little while from now, once the app has settled; any already waiting is reset.</summary>
        private void ScheduleWarmUp()
        {
            _warmUpTimer ??= new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(1.5) };
            _warmUpTimer.Tick -= OnWarmUpTick;
            _warmUpTimer.Tick += OnWarmUpTick;
            _warmUpTimer.Stop();
            _warmUpTimer.Start();
        }

        private void OnWarmUpTick(object? sender, EventArgs e)
        {
            _warmUpTimer?.Stop();
            WarmUp();
        }

        /// <summary>
        /// Goes through the cloaked half of an opening while the menu is put away: shown, cloaked,
        /// where it would open, the pinned grid built and laid out and the All apps tiles prepared,
        /// then hidden again — cloaked and hidden, just as a closed menu is left. Nothing reaches
        /// the screen, and the window is never activated.
        /// <para>
        /// What it saves is the first opening after start-up, or after the app list changes. That
        /// opening used to pay for the first layout of every template and for code not yet
        /// compiled, inside its first frames (110–310ms ones were logged); and a few hundred
        /// milliseconds later it froze for half a second building the All apps tiles, while the
        /// pointer was already on its way to something. <see cref="Prewarm"/> cannot do this: it
        /// lays out a window that has never been shown, and content laid out like that does not
        /// paint.
        /// </para>
        /// </summary>
        private void WarmUp()
        {
            if (_state != State.Hidden || !_index.IsLoaded || _hwnd == IntPtr.Zero) return;
            if (!_pinnedDirty && (_allAppsPrepared || !IsCompact)) return;

            var  clock     = Stopwatch.StartNew();
            bool activates = ShowActivated;

            try
            {
                ShowActivated     = false;
                _placementMonitor = PrimaryMonitor();

                EnsureWindowStyles();
                PositionWindow();
                Cloak(true);
                Show();

                EnsurePinnedBuilt();
                UpdateLayout();
                FitHeightToContent();

                if (_view != View.AllApps) BuildAllAppsTiles();
            }
            catch (Exception ex)
            {
                LogService.Warn($"Warming the menu up failed: {ex.Message}");
            }
            finally
            {
                // The menu may have been asked open while this ran; then it is no longer ours to hide.
                if (_state == State.Hidden)
                {
                    Cloak(true);
                    base.Hide();
                    _placementMonitor = IntPtr.Zero;
                }

                ShowActivated = activates;
            }

            LogService.Debug($"Menu warmed up in {clock.ElapsedMilliseconds}ms.");
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            // The menu is hidden and reused for the life of the process; only shutdown destroys it.
            if (!((App)Application.Current).IsShuttingDown)
            {
                e.Cancel = true;
                Dismiss(animated: true, reason: "close requested");
                return;
            }

            _index.Changed           -= OnIndexChanged;
            _settingsService.Changed -= OnSettingsChanged;
            _outsideClicks.Dispose();
            _ticker.Dispose();
            base.OnClosing(e);
        }

        // ── Placement ────────────────────────────────────────────────────────

        /// <summary>
        /// Positions the menu above the taskbar on the monitor under the cursor, in physical pixels
        /// scaled for that monitor's DPI. Going through SetWindowPos rather than Window.Left/Top is
        /// what keeps this correct on mixed-DPI multi-monitor setups.
        /// </summary>
        public void PositionWindow() => PlaceWindow(moveOnly: false);

        private void PlaceWindow(bool moveOnly)
        {
            if (_hwnd == IntPtr.Zero) _hwnd = new WindowInteropHelper(this).EnsureHandle();

            // The monitor chosen when the menu opened, so a resize while it is up — fitting the
            // height, expanding into All apps — never sends it after a pointer that has wandered
            // onto another screen.
            var monitor = _placementMonitor != IntPtr.Zero ? _placementMonitor : CurrentMonitor();
            var info    = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };

            if (monitor == IntPtr.Zero || !NativeMethods.GetMonitorInfo(monitor, ref info))
            {
                PositionFallback();
                return;
            }

            double scale = MonitorScale(monitor);

            int width  = (int)Math.Round(MenuWidthDip * scale);
            int height = (int)Math.Round(DesiredHeightDip * scale);
            int gap    = (int)Math.Round(TaskbarGapDip * scale);

            var work = info.rcWork;
            int workWidth  = work.Right  - work.Left;
            int workHeight = work.Bottom - work.Top;

            // Never overflow a small or scaled-up screen.
            width  = Math.Min(width,  Math.Max(320, workWidth  - gap * 2));
            height = Math.Min(height, Math.Max(320, workHeight - gap));

            bool centred = !string.Equals(Settings.MenuStyle, "Windows10", StringComparison.OrdinalIgnoreCase);

            int x = centred
                ? work.Left + (workWidth - width) / 2
                : work.Left + gap;

            // A taskbar along the top leaves rcWork below rcMonitor; anywhere else the menu hangs
            // off the bottom of the work area as it does in Windows.
            bool taskbarOnTop = work.Top > info.rcMonitor.Top;

            int y = taskbarOnTop
                ? work.Top + gap
                : work.Bottom - height - gap;

            // The slide: pushed toward the taskbar, behind which the pushed-in part disappears.
            _taskbarOnTop = taskbarOnTop;
            _scale        = scale;
            _workHeightPx = workHeight;
            _heightPx     = height;
            _gapPx        = gap;
            _coverPx      = taskbarOnTop ? work.Top - info.rcMonitor.Top : info.rcMonitor.Bottom - work.Bottom;
            y += taskbarOnTop ? -_slidePx : _slidePx;

            // While sliding, directly beneath the taskbar in the z-order: whatever part of the menu
            // is pushed over the taskbar is hidden by it, so the menu rises out of the taskbar and
            // sinks back into it. Settled, back on top of everything — beneath the taskbar it also
            // sat beneath every shell surface above the taskbar, and one of those covering the menu
            // is a menu nobody can use.
            IntPtr after = _slidePx != 0 && _taskbarHwnd != IntPtr.Zero ? _taskbarHwnd : NativeMethods.HWND_TOPMOST;

            uint flags = NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER;
            if (moveOnly) flags |= NativeMethods.SWP_NOSIZE;

            NativeMethods.SetWindowPos(_hwnd, after, x, y, width, height, flags);

            // A region is in window pixels, so it is only ever right for the size it was cut for.
            if (!moveOnly) ApplyCornerShape();
        }

        // ── Slide ────────────────────────────────────────────────────────────

        /// <summary>
        /// How far the menu is pushed toward the taskbar, in physical pixels: zero when settled,
        /// <see cref="HiddenSlidePx"/> when entirely behind it.
        /// <para>
        /// Every movement of the menu goes through this rather than through its size. Moving a
        /// window is free — Windows slides what is already drawn — where resizing one makes WPF
        /// rebuild its drawing surface, and done frame after frame that flickered the whole menu.
        /// </para>
        /// </summary>
        private int    _slidePx;
        private bool   _taskbarOnTop;
        private int    _heightPx;
        private int    _gapPx;
        private IntPtr _taskbarHwnd;

        // Set when opening had to lift the taskbar out from under _coveredBy, the window that was
        // in the foreground — typically something full-screen — so closing can put it back.
        private bool   _raisedTaskbar;
        private IntPtr _coveredBy;

        private readonly FullScreenTaskbarGuard _taskbarGuard = new();
        private double _scale = 1;
        private int    _workHeightPx;

        /// <summary>Far enough that not one pixel of the menu shows above the taskbar.</summary>
        private int HiddenSlidePx => _heightPx + _gapPx;

        /// <summary>
        /// How much of the display's edge the taskbar covers, in physical pixels — the strip a
        /// menu sliding out from behind it can be uncovered in without being seen.
        /// </summary>
        private int _coverPx;

        private readonly VBlankTicker _ticker;
        private readonly MotionBlur   _blur;

        /// <summary>The running slide's step, called once per display refresh; null when still.</summary>
        private Action<long>? _frameStep;

        /// <summary>How much of the window the slide has uncovered since WPF last rendered it.</summary>
        private int _unpaintedPx;

        /// <summary>How long a rise out from behind the taskbar takes to come to rest once up to speed.</summary>
        private const double RiseLandMs = 170;

        /// <summary>
        /// Moves the menu to <paramref name="targetPx"/> of slide over <paramref name="ms"/>, one
        /// step per refresh of its display, streaked along the way by however far each step went.
        /// </summary>
        /// <param name="fromOffscreen">
        /// The slide brings up part of the window that is off the bottom of the display, which WPF
        /// does not draw until it is on screen. Each step is followed by a full repaint, which
        /// paints each strip as it comes up behind the taskbar — provided no step uncovers more
        /// than the taskbar can hide. So steps are held to that, the curve is reshaped to cruise at
        /// that speed rather than start faster and be cut short, and what is uncovered between two
        /// paints is held to it as well — a paint running late slows the slide rather than letting
        /// it outrun what has been drawn. Filmed without any of this, the lower part of the menu rose
        /// into view see-through and filled in behind it.
        /// </param>
        /// <param name="accelMs">For a reshaped curve, how long it takes to get up to speed.</param>
        private void SlideTo(int targetPx, double ms, Func<double, double> ease, Action? done = null,
                             bool fromOffscreen = false, double accelMs = 0)
        {
            StopFrameAnimation();

            int    from     = _slidePx;
            int    distance = Math.Abs(targetPx - from);
            double stepCap  = double.PositiveInfinity;

            if (fromOffscreen)
            {
                // A little short of the taskbar, for the frame in which the move has reached the
                // screen and the paint has not; never so little that a hidden taskbar stops it dead.
                stepCap = Math.Max(Math.Floor(_coverPx * 0.85), Math.Round(12 * _scale));

                double fastest = stepCap / _ticker.PeriodMs;
                if (distance * PeakRate(ease) / ms > fastest)
                    (ms, ease) = Cruise(distance, fastest, accelMs, RiseLandMs);
            }

            long   start  = Stopwatch.GetTimestamp();
            long   prev   = start;
            int    frames = 0, held = 0;
            double worst  = 0;
            string what   = $"slide {from}→{targetPx}px";

            Action<long>? self = null;
            self = stamp =>
            {
                if (!ReferenceEquals(_frameStep, self)) return;   // stopped, or superseded

                // What this step may uncover before the last ones have been painted.
                double room = stepCap - _unpaintedPx;
                if (room < 1)
                {
                    held++;
                    return;
                }

                double now = (stamp - start) * 1000.0 / Stopwatch.Frequency;
                worst = Math.Max(worst, (stamp - prev) * 1000.0 / Stopwatch.Frequency);
                prev  = stamp;
                frames++;

                double t      = ms <= 0 ? 1 : Math.Min(1, now / ms);
                int    wanted = t >= 1 ? targetPx : (int)Math.Round(from + (targetPx - from) * ease(t));
                int    step   = wanted - _slidePx;
                if (Math.Abs(step) > room) step = Math.Sign(step) * (int)room;

                _slidePx += step;
                PlaceWindow(moveOnly: true);
                _blur.Set(0, step);

                if (fromOffscreen)
                {
                    _unpaintedPx += Math.Abs(step);
                    RootBorder.InvalidateVisual();
                }

                if (_slidePx != targetPx) return;

                StopFrameAnimation();
                _blur.Clear();
                LogService.Debug($"Animation ({what}): {frames} frames in {now:0}ms, longest frame {worst:0}ms" +
                                 (held > 0 ? $", {held} held for paint." : "."));
                done?.Invoke();
            };

            _frameStep         = self;
            _unpaintedPx = 0;
            CompositionTarget.Rendering += OnRendered;
            _ticker.Start(_placementMonitor != IntPtr.Zero ? _placementMonitor : CurrentMonitor());
        }

        private void OnVBlank(long stamp) => _frameStep?.Invoke(stamp);

        private void OnRendered(object? sender, EventArgs e) => _unpaintedPx = 0;

        private void StopFrameAnimation()
        {
            if (_frameStep is null) return;

            _frameStep = null;
            _ticker.Stop();
            CompositionTarget.Rendering -= OnRendered;
        }

        /// <summary>The steepest part of <paramref name="ease"/>, as progress per unit of time.</summary>
        private static double PeakRate(Func<double, double> ease)
        {
            const int n = 200;
            double peak = 0, last = ease(0);

            for (int i = 1; i <= n; i++)
            {
                double next = ease(i / (double)n);
                peak = Math.Max(peak, Math.Abs(next - last) * n);
                last = next;
            }

            return peak;
        }

        /// <summary>
        /// A curve over <paramref name="distance"/> pixels that never goes faster than
        /// <paramref name="fastest"/> pixels a millisecond: eased up to that speed over
        /// <paramref name="accelMs"/>, held there, then eased to rest over <paramref name="landMs"/>.
        /// Returns its length, and its progress as a function of time, both 0 to 1.
        /// </summary>
        private static (double ms, Func<double, double> ease) Cruise(double distance, double fastest,
                                                                     double accelMs, double landMs)
        {
            if (distance < 1) return (0, _ => 1);

            // Each cubic ramp covers a third of what full speed would over the same time.
            double ramps = fastest * (accelMs + landMs) / 3;
            if (ramps > distance)
            {
                double k = distance / ramps;
                accelMs *= k;
                landMs  *= k;
                ramps    = distance;
            }

            double cruiseMs = (distance - ramps) / fastest;
            double total    = accelMs + cruiseMs + landMs;
            double accelPx  = fastest * accelMs / 3;
            double cruisePx = fastest * cruiseMs;

            return (total, t =>
            {
                double ms = t * total;
                double px;

                if (ms < accelMs)
                {
                    double u = ms / accelMs;
                    px = accelPx * u * u * u;
                }
                else if (ms < accelMs + cruiseMs)
                {
                    px = accelPx + fastest * (ms - accelMs);
                }
                else
                {
                    double u = landMs <= 0 ? 1 : Math.Min(1, (ms - accelMs - cruiseMs) / landMs);
                    px = accelPx + cruisePx + fastest * landMs / 3 * (1 - Math.Pow(1 - u, 3));
                }

                return px / distance;
            });
        }

        private static double EaseOut(double t)   => 1 - Math.Pow(1 - t, 4);   // quick away, long soft landing
        private static double EaseIn(double t)    => t * t * t;
        private static double EaseInOut(double t) => t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;

        /// <summary>
        /// Fitted to the content each time the menu opens — see <see cref="FitHeightToContent"/> —
        /// and then fixed until it closes, so it never resizes under the pointer.
        /// </summary>
        private double DesiredHeightDip => _heightDip;

        private double _heightDip = DefaultMaxHeightDip;

        /// <summary>
        /// Sizes the window to what it is showing, between <see cref="FloorHeightDip"/> and
        /// <see cref="MaxHeightDip"/>. A fixed height left a third of the menu empty below a short
        /// pinned grid; past the maximum the grid scrolls as before.
        /// <para>
        /// Runs while the window is still cloaked, after the grid is built, so the resize is never
        /// seen. Measuring with an unbounded height makes every star row report its content's
        /// natural size; an open list (All apps in place of Pinned) has no natural size short of
        /// every row, so that view simply gets the maximum.
        /// </para>
        /// <para>
        /// Worked out from the pinned ScrollViewer after a real layout pass — the menu as it
        /// stands, less the part the scroller is showing, plus everything the scroller holds —
        /// rather than by measuring the window with an unbounded height, which came out more than
        /// a hundred pixels short and cut the Recommended strip in half.
        /// </para>
        /// </summary>
        private void FitHeightToContent()
        {
            // Mid-transition the expansion owns the height; a refit now would cut it off half-way.
            if (_transitioning) return;

            if (_view != View.Pinned || RootBorder.ActualHeight <= 0)
            {
                SetHeight(MaxHeightDip);
                return;
            }

            double natural = PinnedNaturalHeightDip();
            double fitted  = PinnedHeightDip();

            LogService.Debug($"Menu height: content wants {natural:0}, fitted to {fitted:0} (was {_heightDip:0}).");
            SetHeight(fitted);
        }

        /// <summary>
        /// The height for Pinned: what it was dragged to, if it has been, otherwise enough for every
        /// pin, within the floor and the maximum either way.
        /// </summary>
        private double PinnedHeightDip() =>
            Math.Clamp(Settings.MenuHeight > 0 ? Settings.MenuHeight : PinnedNaturalHeightDip(),
                       FloorHeightDip, MaxHeightDip);

        /// <summary>
        /// The height the menu needs to show every pin without scrolling, as laid out now — and,
        /// with Recommended in its own column, every item there too. The space added under the last
        /// page of pins is left out; it is only there so that page can be scrolled to the top.
        /// </summary>
        private double PinnedNaturalHeightDip()
        {
            double pins = RootBorder.ActualHeight - PinnedScroll.ViewportHeight +
                          PinnedScroll.ExtentHeight - _lastPagePadDip;

            if (RecommendedBeside && RecommendedSideColumn.IsVisible)
                pins = Math.Max(pins, RootBorder.ActualHeight - RecommendedSideScroll.ViewportHeight +
                                      RecommendedSideScroll.ExtentHeight);

            return Math.Ceiling(pins);
        }

        private void SetHeight(double fitted)
        {
            if (Math.Abs(fitted - _heightDip) < 1) return;

            ClosePowerTray();   // level with the menu as it was; it would not be any more

            _heightDip = fitted;
            PositionWindow();
            UpdateLayout();
        }

        /// <summary>The main display — the one Windows calls primary, whose top-left is the origin.</summary>
        private static IntPtr PrimaryMonitor() =>
            NativeMethods.MonitorFromPoint(new NativeMethods.POINT { X = 0, Y = 0 }, NativeMethods.MONITOR_DEFAULTTOPRIMARY);

        private static IntPtr CurrentMonitor()
        {
            return NativeMethods.GetCursorPos(out var cursor)
                ? NativeMethods.MonitorFromPoint(cursor, NativeMethods.MONITOR_DEFAULTTONEAREST)
                : IntPtr.Zero;
        }

        private static double MonitorScale(IntPtr monitor)
        {
            try
            {
                if (NativeMethods.GetDpiForMonitor(monitor, NativeMethods.MDT_EFFECTIVE_DPI,
                                                  out uint dpiX, out _) == 0 && dpiX > 0)
                    return dpiX / 96.0;
            }
            catch { /* shcore is unavailable on very old builds */ }

            return 1.0;
        }

        private void PositionFallback()
        {
            var area = SystemParameters.WorkArea;
            Width  = MenuWidthDip;
            Height = DesiredHeightDip;
            Left   = string.Equals(Settings.MenuStyle, "Windows10", StringComparison.OrdinalIgnoreCase)
                ? area.Left + TaskbarGapDip
                : area.Left + (area.Width - Width) / 2;
            Top = area.Bottom - Height - TaskbarGapDip;
        }

        // ── Show / hide ──────────────────────────────────────────────────────

        /// <summary>
        /// Hides the window from the screen while leaving it composed, laid out and rendering.
        /// <para>
        /// The backdrop is the reason this is needed. Acrylic is drawn by DWM behind the window
        /// frame, somewhere no brush of ours can reach: it arrives whole the instant the window is
        /// shown, whatever WPF is doing with the opacity of its contents. So the menu used to open
        /// as a bare pane of frosted glass — held for however long building the tiles took — and
        /// only then filled in.
        /// </para>
        /// <para>
        /// Hiding the window instead is no good, because a ScrollViewer laid out in a hidden window
        /// settles on an empty viewport and never paints again. Cloaking is the way out: the window
        /// is genuinely absent from the screen, yet lays out and renders as if it were not, so the
        /// menu is built, measured and painted in full before a single pixel of it is on show.
        /// </para>
        /// </summary>
        private void Cloak(bool cloaked)
        {
            if (_hwnd == IntPtr.Zero) return;

            int value = cloaked ? 1 : 0;
            NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DWMWA_CLOAK, ref value, sizeof(int));
        }

        // The rise out of the taskbar, and the quicker drop back into it.
        private const double OpenMs  = 280;
        private const double CloseMs = 190;

        public bool IsMenuOpen => _state is State.Open or State.Opening;

        /// <param name="onPrimary">
        /// Open on the main display rather than the one under the pointer. The Windows key has no
        /// place of its own on screen, so it always means the main taskbar; a click on another
        /// taskbar's Start button still opens there.
        /// </param>
        public void Open(bool onPrimary = false)
        {
            if (_state is State.Open or State.Opening) return;

            _state    = State.Opening;
            _openedAt = Environment.TickCount64;

            LogService.Info("Menu opening.");

            SearchBox.Text = string.Empty;
            ShowView(_lastNonSearchView, animate: false);

            _placementMonitor = onPrimary ? PrimaryMonitor() : CurrentMonitor();
            _taskbarHwnd      = Taskbar.OnMonitor(_placementMonitor);
            _slidePx          = 0;

            // The taskbar comes up with the menu, as it does for the shell's Start — over a
            // full-screen window it would otherwise stay buried. Before placing the menu, which
            // then settles above it.
            _taskbarGuard.Disarm();
            _coveredBy     = NativeMethods.GetForegroundWindow();
            bool demoted   = Taskbar.Raise(_taskbarHwnd);

            // Not only when the taskbar was demoted just now: opened again before an earlier
            // raise was put back, it is already topmost, and that is no reason to leave it there.
            _raisedTaskbar = demoted || FullScreenTaskbarGuard.IsFullScreen(_coveredBy, _placementMonitor);

            EnsureWindowStyles();
            PositionWindow();
            PlaceResizeGrip();

            // Cloaked before it is shown and uncloaked a frame later, once the tiles are built
            // and painted, so the opening is of a finished menu rather than of an empty pane that
            // fills in afterwards.
            Cloak(true);

            RootBorder.BeginAnimation(OpacityProperty, null);
            RootBorder.Opacity = 1;
            // The whole window moves now, not its contents; these stay at rest.
            MenuScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            MenuScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            MenuTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            MenuScale.ScaleX = MenuScale.ScaleY = 1;
            MenuTranslate.Y  = 0;

            Show();

            // Populate only once the window is on screen. A ScrollViewer laid out inside a hidden
            // window settles on an empty viewport, and the clip it derives from that survives the
            // window being shown again — the tiles are measured and arranged correctly but never
            // painted. Building here costs nothing visually because the root is still at zero
            // opacity until the fade below.
            RefreshLiveFolders();
            EnsurePinnedBuilt();
            UpdateLayout();
            FitHeightToContent();
            ResetPinnedPage();
            RefreshFooterToggles();

            NativeMethods.ForceForeground(_hwnd);
            Activate();

            _foregroundNudge.Stop();
            _foregroundNudge.Start();

            // After the window is up: the click that summoned the menu from the taskbar is
            // already behind us and cannot be mistaken for one outside it.
            _outsideClicks.Arm();

            RevealOnNextFrame();

            Dispatcher.InvokeAsync(() => _ = FinishOpeningAsync(), DispatcherPriority.Input);
        }

        /// <summary>
        /// The rest of opening, once the window is up: the keyboard, the held keystrokes, and
        /// getting All apps ready. Asynchronous so that a fight over the foreground never holds the
        /// UI thread while the menu is rising.
        /// </summary>
        private async Task FinishOpeningAsync()
        {
            try
            {
                if (_state is not (State.Opening or State.Open)) return;

                // Typing goes nowhere unless the window is the foreground *and* the search box
                // holds the keyboard; check both rather than assume the calls above landed.
                if (!HoldsForeground)
                {
                    await TakeForegroundAsync();
                    if (_state is not (State.Opening or State.Open)) return;
                    Activate();
                }

                FocusSearchBox();
                Keyboard.Focus(SearchBox);

                bool ready = HoldsForeground && SearchBox.IsKeyboardFocused;

                // Who holds the foreground is only worth asking when it is not us.
                if (ready) LogService.Debug("Menu ready for typing.");
                else       LogService.Warn($"Menu open but not ready for typing (foreground={HoldsForeground}, " +
                                           $"search box focused={SearchBox.IsKeyboardFocused}, " +
                                           $"foreground window {NativeMethods.DescribeForegroundWindow()}).");

                // Before the held keystrokes are let go, so they come here rather than following
                // the foreground into the shell's hidden search window.
                SetKeyboardCapture(!HoldsForeground);

                // Hands over anything typed since the Windows key went down.
                ReadyForInput?.Invoke(this, EventArgs.Empty);

                // Once the menu has settled, get All apps ready so the first expansion is smooth.
                if (!_allAppsPrepared) StartPrepareTimer();
            }
            catch (Exception ex)
            {
                LogService.Warn($"Finishing the opening failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Raised once an opening menu has the foreground and its search box has the keyboard —
        /// the moment keystrokes held since the Windows key can be let go into it.
        /// </summary>
        public event EventHandler? ReadyForInput;

        /// <summary>
        /// Uncloaks the menu and starts its opening animation, once there is a painted frame to
        /// show — and, failing that, shortly afterwards regardless.
        /// <para>
        /// The frame is what we would like to wait for: started inline instead, the animation's
        /// clock begins during the layout pass above and its first several frames are simply
        /// missed, so a fast open reads as a jump rather than a movement.
        /// </para>
        /// <para>
        /// The timer is what we cannot do without. A cloaked window is not always one WPF chooses
        /// to render, and waiting on a render that never comes leaves the menu shown, focused,
        /// swallowing every keystroke, and invisible — far worse than any animation it was there
        /// to smooth. Whichever arrives first reveals the window; the other is cancelled.
        /// </para>
        /// </summary>
        private void RevealOnNextFrame()
        {
            EventHandler?    onFrame  = null;
            DispatcherTimer? watchdog = null;
            bool             revealed = false;

            void Reveal(string via)
            {
                if (revealed) return;
                revealed = true;

                CompositionTarget.Rendering -= onFrame;
                watchdog?.Stop();

                // Unconditional: a menu dismissed inside that first frame is already fading out,
                // and leaving it cloaked would hide the closing animation rather than skip it.
                // FinishClose cloaks it again on the way down.
                // Starts entirely behind the taskbar, out of sight, and rises from there.
                if (_state == State.Opening)
                {
                    _slidePx = HiddenSlidePx;
                    PlaceWindow(moveOnly: true);
                }

                Cloak(false);
                LogService.Debug($"Menu revealed ({via}).");

                if (_state == State.Opening) AnimateOpen();
            }

            onFrame = (_, _) => Reveal("frame");
            CompositionTarget.Rendering += onFrame;

            watchdog = new DispatcherTimer(DispatcherPriority.Send)
            {
                Interval = TimeSpan.FromMilliseconds(80)
            };
            watchdog.Tick += (_, _) => Reveal("watchdog");
            watchdog.Start();
        }

        /// <summary>
        /// Rises out of the taskbar into place. The whole window moves — backdrop and all — where
        /// the old opening could only move the contents inside a backdrop that was already there
        /// in full, which read as a frosted pane appearing with its contents shuffling into it.
        /// <para>
        /// Repainted on every step: the rise starts with the menu almost wholly below the bottom of
        /// the display, where WPF draws nothing, so without it each strip rose into view unpainted
        /// and the menu came up see-through, filling in from the top. Closing needs none of this —
        /// it starts fully on screen and fully drawn, and only ever moves off it.
        /// </para>
        /// </summary>
        private void AnimateOpen() =>
            SlideTo(0, OpenMs, EaseOut, () =>
            {
                if (_state != State.Opening) return;
                _state = State.Open;
                FlushHeldSearch();
            }, fromOffscreen: true);

        /// <param name="reason">
        /// Recorded in the log. "The menu closed" is not a useful diagnosis on its own — closing
        /// because the user pressed Escape and closing because something stole the foreground look
        /// identical from the outside and mean entirely different things.
        /// </param>
        public void Dismiss(bool animated, string reason = "request")
        {
            if (_state is State.Hidden or State.Closing) return;

            _state       = State.Closing;
            _dismissedAt = Environment.TickCount64;

            LogService.Info($"Menu dismissing after {Environment.TickCount64 - _openedAt}ms ({reason}).");

            _foregroundNudge.Stop();
            SetKeyboardCapture(false);
            _outsideClicks.Disarm();
            StopFrameAnimation();
            FolderPopup.IsOpen = false;
            ClosePowerTray();
            CloseAllAppsFlyout();

            _searchDebounce.Stop();
            _searchCts?.Cancel();

            if (!animated)
            {
                FinishClose();
                return;
            }

            // Sinks back into the taskbar, mirroring the opening. Carried on from wherever the menu
            // is, so a close part-way through an opening reverses it rather than jumping first.
            SlideTo(HiddenSlidePx, CloseMs, EaseIn, FinishClose);
        }

        private void FinishClose()
        {
            // Open() may have run while the fade was still playing; if so this is a stale callback.
            if (_state != State.Closing) return;

            // Cloaked before it is hidden, and left that way: the acrylic outlives the content
            // fade by a frame or two otherwise, and the menu signs off as an empty pane.
            Cloak(true);
            base.Hide();
            _state = State.Hidden;
            _placementMonitor = IntPtr.Zero;
            RestoreTaskbar();
            StopFrameAnimation();
            _blur.Clear();
            _slidePx = 0;
            _transitioning = false;

            // A transition cut short by the close can leave a view mid-fade; none may start the
            // next opening invisible.
            foreach (var view in new FrameworkElement[] { PinnedView, AllAppsView, SearchView, Footer })
            {
                view.BeginAnimation(OpacityProperty, null);
                view.Opacity = 1;
            }

            // Compact always reopens compact, whatever it was left showing.
            if (IsCompact)
            {
                _lastNonSearchView = View.Pinned;
                ExpandChevronRotate.BeginAnimation(RotateTransform.AngleProperty, null);
                ExpandChevronRotate.Angle = 0;
                ExpandLabel.Text = "All apps";
            }

            _searchResults.Clear();
            SearchBox.Text = string.Empty;

            _ = RefreshRecommended();
        }

        /// <summary>
        /// Sends a taskbar that opening raised back beneath a full-screen window, whenever one is
        /// in front again — now or in the next few seconds (see <see cref="FullScreenTaskbarGuard"/>).
        /// Anything else up front (an app just launched from the menu, say) is not full-screen,
        /// and there the taskbar belongs on top.
        /// </summary>
        private void RestoreTaskbar()
        {
            if (!_raisedTaskbar) return;

            _raisedTaskbar = false;
            _taskbarGuard.Arm(_taskbarHwnd);
        }

        public void Toggle(bool onPrimary = false)
        {
            if (IsMenuOpen) Dismiss(animated: true, reason: "toggle");
            else            Open(onPrimary);
        }

        /// <summary>
        /// True for a short while after the menu closes. The taskbar's Start button reaches us as
        /// "the shell tried to open its menu", by which time clicking it has already deactivated
        /// and closed ours; without this the button could never be used to close the menu.
        /// </summary>
        public bool WasJustDismissed =>
            _state is State.Hidden or State.Closing &&
            Environment.TickCount64 - _dismissedAt < DismissGraceMs;

        private void OnWindowDeactivated()
        {
            if (_state != State.Open) return;

            // A drag, a folder flyout or a context menu can take focus without the user having
            // asked for the menu to go away. Whether this was one of those or a genuine click
            // elsewhere is only knowable once the guard lifts, so record it and decide then.
            if (_deactivateGuard > 0)
            {
                _focusLostWhileGuarded = true;
                LogService.Debug("Deactivated while guarded; holding the menu open.");
                return;
            }

            // The All apps panel is never meant to take the foreground; if it did anyway, that is
            // the user working inside Start, not leaving it.
            if (IsAllAppsFlyoutOpen && NativeMethods.GetForegroundWindow() == _allAppsFlyout!.Handle)
            {
                LogService.Debug("The All apps panel took the foreground; giving it back to the menu.");
                ReassertForeground();
                return;
            }

            long open = Environment.TickCount64 - _openedAt;

            if (open < ActivationGraceMs)
            {
                LogService.Info($"Focus lost {open}ms after opening; taking it back.");
                ReassertForeground();
                return;
            }

            LogService.Info($"Focus lost {open}ms after opening; closing.");
            Dismiss(animated: true, reason: "focus lost");
        }

        /// <summary>
        /// A mouse button went down somewhere on the desktop while the menu was open. Anywhere but
        /// on one of this app's own windows — the menu, the All apps panel, a folder, a context menu
        /// — closes the menu, whether or not it ever held the foreground.
        /// </summary>
        private void OnMouseButtonAnywhere(NativeMethods.POINT point)
        {
            if (_state is not (State.Open or State.Opening)) return;
            // The hook reports physical pixels; window rectangles here are in this process's DPI space.
            if (_hwnd != IntPtr.Zero) NativeMethods.PhysicalToLogicalPointForPerMonitorDPI(_hwnd, ref point);

            if (IsOverOwnWindow(point)) return;

            LogService.Info($"Click outside the menu at ({point.X},{point.Y}) " +
                            $"{Environment.TickCount64 - _openedAt}ms after opening; closing.");
            Dismiss(animated: true, reason: "click outside");
        }

        /// <summary>
        /// True when <paramref name="point"/> is over a visible window of the UI thread. Popups and
        /// context menus are top-level windows of their own, so this covers them without having to
        /// know which happen to be open. Rectangles only — no hit-test messages, nothing that could
        /// wait on another process.
        /// </summary>
        private static bool IsOverOwnWindow(NativeMethods.POINT point)
        {
            bool hit = false;
            var seen = new List<string>();

            NativeMethods.EnumThreadWindows(NativeMethods.GetCurrentThreadId(), (hwnd, _) =>
            {
                if (!NativeMethods.IsWindowVisible(hwnd) || !NativeMethods.GetWindowRect(hwnd, out var r)) return true;

                seen.Add($"({r.Left},{r.Top})-({r.Right},{r.Bottom})");

                if (point.X >= r.Left && point.X < r.Right && point.Y >= r.Top && point.Y < r.Bottom)
                {
                    hit = true;
                    return false;
                }
                return true;
            }, IntPtr.Zero);

            if (!hit) LogService.Debug($"Own windows at the time: {(seen.Count == 0 ? "none" : string.Join(", ", seen))}.");
            return hit;
        }

        private async void ReassertForeground()
        {
            if (_state is not (State.Open or State.Opening) || _hwnd == IntPtr.Zero) return;
            if (HoldsForeground) return;   // not IsActive, which can be true while another window has it

            try
            {
                await TakeForegroundAsync();
            }
            catch (Exception ex)
            {
                LogService.Warn($"Taking the foreground back failed: {ex.Message}");
            }

            // The menu may have gone while that waited.
            if (_state is not (State.Open or State.Opening)) return;

            Activate();

            // Taking the foreground back does not hand the keyboard back to the search box.
            if (!IsKeyboardFocusWithin) FocusSearchBox();
        }

        private bool HoldsForeground => _hwnd != IntPtr.Zero && NativeMethods.GetForegroundWindow() == _hwnd;

        /// <summary>
        /// Makes this window the real foreground window — checked against Windows, not against
        /// WPF's IsActive, which can report true while the foreground belongs to someone else.
        /// <para>
        /// That is exactly what opening from the Start button does: the shell's search window
        /// (SearchHost) keeps the foreground while we hide it, WPF calls the menu active, and every
        /// keystroke goes into a search box nobody can see. Attaching to SearchHost's input queue
        /// is refused — it is a sandboxed app — so when the ordinary route fails, a tagged Alt
        /// press is sent around the request: Windows lifts its foreground lock while Alt is down,
        /// for this very purpose. The press goes down before and comes up after, so no app sees a
        /// complete Alt tap and none of them opens its menu bar.
        /// </para>
        /// </summary>
        private async Task<bool> TakeForegroundAsync()
        {
            if (HoldsForeground) return true;

            NativeMethods.ForceForeground(_hwnd);
            if (HoldsForeground) return true;

            // One attempt at a time: two would interleave their Alt presses.
            if (_takingForeground) return false;
            _takingForeground = true;

            try
            {
                string refusedBy = NativeMethods.DescribeForegroundWindow();

                // The injected press is queued, and passes through the keyboard hook's own thread
                // before Windows acts on it; asking for the foreground straight after sending it
                // asked before Alt was down, and was refused all the same. Wait until Windows sees
                // it held — yielding between looks rather than sleeping, which held the UI thread
                // for up to 60ms in the middle of the opening slide.
                NativeMethods.SendTaggedKey(NativeMethods.VK_MENU, keyUp: false, extended: false);

                var waited = Stopwatch.StartNew();
                while ((NativeMethods.GetAsyncKeyState(NativeMethods.VK_MENU) & 0x8000) == 0 &&
                       waited.ElapsedMilliseconds < 60)
                    await Dispatcher.Yield(DispatcherPriority.Input);

                NativeMethods.SetForegroundWindow(_hwnd);
                NativeMethods.SendTaggedKey(NativeMethods.VK_MENU, keyUp: true, extended: false);

                string via = "the Alt unlock";

                if (!HoldsForeground)
                {
                    // The last resort Windows keeps for exactly this: switching to a window on the
                    // user's behalf, which the foreground lock does not apply to.
                    NativeMethods.SwitchToThisWindow(_hwnd, true);
                    via = "SwitchToThisWindow";
                }

                bool held = HoldsForeground;
                LogService.Info($"Foreground refused by {refusedBy}; {(held ? $"taken via {via}" : "every route refused")}.");
                return held;
            }
            finally
            {
                _takingForeground = false;
            }
        }

        private bool _takingForeground;

        /// <summary>Keeps the menu open for as long as <paramref name="menu"/> is up.</summary>
        private void GuardDeactivation(ContextMenu menu)
        {
            menu.Opened += (_, _) => _deactivateGuard++;
            menu.Closed += (_, _) => ReleaseDeactivationGuard();
        }

        /// <param name="dismissIfFocusLost">
        /// False for a drag, which must never end in the menu closing under the tile. A menu or
        /// flyout is different: if the focus went somewhere else entirely while it was up, the
        /// user was clicking away from Start, and the deactivation held back until now stands.
        /// </param>
        private void ReleaseDeactivationGuard(bool dismissIfFocusLost = true)
        {
            if (_deactivateGuard > 0) _deactivateGuard--;
            if (_deactivateGuard > 0) return;

            bool lost = _focusLostWhileGuarded;
            _focusLostWhileGuarded = false;

            if (!lost) return;

            if (dismissIfFocusLost && !IsActive) Dismiss(animated: true, reason: "focus lost while guarded");
            else                                 ReassertForeground();
        }

        // ── Index / data ─────────────────────────────────────────────────────

        private void OnIndexChanged(object? sender, EventArgs e) =>
            Dispatcher.InvokeAsync(() =>
            {
                BindAllAppsList();
                _allAppsFlyout?.SetApps(_index.Apps, ShowsRecentlyAdded ? _index.RecentlyAdded : Array.Empty<AppEntry>());
                _allAppsPrepared = false;   // new tiles to build for the new index
                _pinnedDirty = true;

                // Against a fresh index, which is the one that knows what is still installed.
                if (LaunchTallies.Tidy(Settings, id => _index.FindById(id) is not null, _index.Apps.Count, DateTime.Now))
                    _settingsService.SaveDeferred();
                if (IsMenuOpen) EnsurePinnedBuilt();
                LoadingText.Visibility = Visibility.Collapsed;

                // Rebuilt now, while it is put away, rather than in the next opening.
                if (_prewarmed) ScheduleWarmUp();
            }, DispatcherPriority.Background);

        /// <summary>
        /// The settings window saved. It can replace what the grid was built from — "Reset pinned
        /// apps" empties it outright — and the grid is what gets written back on the next drag, so
        /// an un-rebuilt grid quietly undid the reset. Recommended is refreshed for the same reason:
        /// switching it off used to leave the strip on screen, squeezed into the shorter window,
        /// until the menu had been closed once more.
        /// </summary>
        private void OnSettingsChanged(object? sender, EventArgs e)
        {
            _fileIndex.SetEnabled(Settings.IndexFileNames, TimeSpan.FromSeconds(1));

            _pinnedDirty = true;
            if (IsMenuOpen && _view == View.Pinned) EnsurePinnedBuilt();

            if (IsCompact || Settings.AllAppsStyle != AllAppsMode.Flyout) CloseAllAppsFlyout();

            ApplyLayoutMode();

            // Switching layout, or the section itself, changes whether the list carries it.
            if (_index.IsLoaded && AllAppsList.ItemsSource is not null && _allAppsBoundRecent != ShowsRecentlyAdded)
                BindAllAppsList();
            _allAppsFlyout?.SetApps(_index.Apps, ShowsRecentlyAdded ? _index.RecentlyAdded : Array.Empty<AppEntry>());

            if (IsMenuOpen && _view == View.AllApps) ShowView(View.AllApps, animate: false);

            _ = RefreshRecommended();
        }

        private void BindAllAppsList()
        {
            // The index is already name-sorted, so the view only needs to group: adding a
            // SortDescription here would re-sort several hundred items on every rebuild. Groups
            // come out in the order their first item does, which puts Recently added on top.
            _allAppsBoundRecent = ShowsRecentlyAdded;
            var view = new ListCollectionView(WithRecentlyAdded(_index, _allAppsBoundRecent));
            view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(AppEntry.Group)));
            AllAppsList.ItemsSource = view;

            // The tile page, once it has been shown, follows the index like the list does.
            if (AllAppsGrid.ItemsSource is not null) AllAppsGrid.ItemsSource = view;
        }

        /// <summary>
        /// Recently added belongs to the Standard layout's list. Compact's tiles share the list's
        /// view, and there the section is left out.
        /// </summary>
        private bool ShowsRecentlyAdded => !IsCompact && Settings.ShowRecentlyAdded;

        /// <summary>Whether the list as bound has the section, so a settings change knows to rebind.</summary>
        private bool _allAppsBoundRecent;

        /// <summary>Every app, with copies of the newest ones in front under their own heading.</summary>
        private static List<AppEntry> WithRecentlyAdded(AppIndexService index, bool include)
        {
            var list = new List<AppEntry>(index.Apps.Count + FirstSeenStore.MaxShown);
            if (include) list.AddRange(index.RecentlyAdded.Select(a => a.AsRecentlyAdded()));
            list.AddRange(index.Apps);
            return list;
        }

        /// <summary>
        /// Refreshed after the menu closes rather than as it opens, so the open path never waits on
        /// the Recent Items folder and the window height is already settled before it is positioned.
        /// </summary>
        private async Task RefreshRecommended()
        {
            if (!Settings.ShowRecommended || Settings.RecommendedCount == 0)
            {
                RecommendedList.ItemsSource   = null;
                RecommendedSection.Visibility = Visibility.Collapsed;
                return;
            }

            // Enough for the list More opens up, read in one go so opening it is instant.
            int wanted = Settings.RecommendedCount * RecommendedExpansion;

            List<RecentFileEntry> files;
            try   { files = await _recent.GetRecentFilesAsync(wanted); }
            catch { return; }

            // Windows only fills the Recent Items folder when "show recently opened items" is on.
            // Rather than leave a dead panel, top the strip up with the apps this menu has launched
            // most, which is the other half of what Windows' own Recommended shows.
            if (files.Count < wanted)
                files.AddRange(FrequentApps(wanted - files.Count, files.Select(f => f.TargetPath)));

            // The setting may have been switched off while the files were being read.
            if (!Settings.ShowRecommended) return;

            _recommended         = files;
            _recommendedExpanded = false;
            MoreRecentChevron.BeginAnimation(RotateTransform.AngleProperty, null);
            MoreRecentChevron.Angle = 0;
            ShowRecommended();
            RecommendedSection.Visibility = files.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            // Normally ready long before the menu opens; the first opening after start-up can beat
            // it, and would otherwise stay sized for a menu without the strip.
            if (IsMenuOpen) _ = Dispatcher.InvokeAsync(FitHeightToContent, DispatcherPriority.Loaded);
        }

        // ── Recommended, folded and open ─────────────────────────────────────

        /// <summary>How many times the usual number of items More opens the list up to.</summary>
        private const int RecommendedExpansion = 3;

        private List<RecentFileEntry> _recommended = new();

        /// <summary>Whether More has been clicked since the menu last closed.</summary>
        private bool _recommendedExpanded;

        /// <summary>
        /// The usual handful of items, or all of them once More is clicked — when the button reads
        /// Less, with its arrow turned to point down.
        /// </summary>
        private void ShowRecommended()
        {
            int shown = _recommendedExpanded ? _recommended.Count : Math.Max(1, Settings.RecommendedCount);
            RecommendedList.ItemsSource = _recommended.Take(shown).ToList();

            // Nothing more to show: More would only swap the label.
            MoreRecentButton.Visibility = _recommended.Count > Settings.RecommendedCount
                ? Visibility.Visible : Visibility.Collapsed;

            MoreRecentText.Text = _recommendedExpanded ? "Less" : "More";
            System.Windows.Automation.AutomationProperties.SetName(MoreRecentButton,
                _recommendedExpanded ? "Show fewer recommended items" : "Show more recommended items");
        }

        private void MoreRecent_Click(object sender, RoutedEventArgs e)
        {
            _recommendedExpanded = !_recommendedExpanded;
            ShowRecommended();

            MoreRecentChevron.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(_recommendedExpanded ? 90 : 0, TimeSpan.FromMilliseconds(150))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });

            // The list grows or shrinks by whole rows; let the menu follow it.
            _ = Dispatcher.InvokeAsync(FitHeightToContent, DispatcherPriority.Loaded);
        }

        private IEnumerable<RecentFileEntry> FrequentApps(int count, IEnumerable<string> exclude)
        {
            var skip = new HashSet<string>(exclude, StringComparer.OrdinalIgnoreCase);

            return Settings.LaunchCounts
                .OrderByDescending(pair => pair.Value)
                .Select(pair => _index.FindById(pair.Key))
                .Where(app => app is not null && skip.Add(app.Id))
                .Take(count)
                .Select(app => new RecentFileEntry
                {
                    Name             = app!.Name,
                    Path             = app.Id,
                    TargetPath       = app.Id,
                    SubtitleOverride = "Frequently used",
                    App              = app,
                });
        }

        // ── Pinned grid ──────────────────────────────────────────────────────

        private void EnsurePinnedBuilt()
        {
            if (!_pinnedDirty) return;

            if (!_index.IsLoaded)
            {
                LoadingText.Visibility = Visibility.Visible;
                return;
            }

            LoadingText.Visibility = Visibility.Collapsed;

            // Stay dirty if nothing resolved, so a later index refresh gets another go rather than
            // leaving the grid permanently blank.
            _pinnedDirty = !RebuildPinnedView();
        }

        /// <summary>Returns false when saved pins exist but none of them resolved against the index.</summary>
        private bool RebuildPinnedView()
        {
            FolderPopup.IsOpen = false;
            GroupsPanel.Children.Clear();
            _groupPanels.Clear();

            if (Settings.PinnedGroups.Count == 0)
                SeedDefaultPins();

            int expected = 0, built = 0;

            foreach (var group in Settings.PinnedGroups.OrderBy(g => g.Order))
            {
                expected += group.Apps.Sum(a => a.Items?.Count ?? 1);
                GroupsPanel.Children.Add(BuildGroupContainer(group, out int added));
                built += added;
            }

            bool usable = expected == 0 || built > 0;

            if (!usable)
                LogService.Warn($"Pinned grid: none of {expected} saved pins resolved against " +
                                $"an index of {_index.Apps.Count} apps; will retry after the next refresh.");
            else
                LogService.Debug($"Pinned grid built: {built}/{expected} pins across " +
                                 $"{_groupPanels.Count} groups.");

            return usable;
        }

        /// <summary>
        /// First run: migrate the legacy flat pin list if there is one, otherwise pin the apps most
        /// people expect to find, falling back to whatever else is installed.
        /// </summary>
        private void SeedDefaultPins()
        {
            var group = new PinnedGroup { Name = string.Empty, Order = 0 };

            if (Settings.PinnedApps.Count > 0)
            {
                group.Apps = Settings.PinnedApps.OrderBy(p => p.Order).ToList();
            }
            else
            {
                string[] preferred =
                {
                    "Edge", "File Explorer", "Settings", "Mail", "Calendar", "Microsoft Store",
                    "Photos", "Calculator", "Notepad", "Terminal", "Snipping Tool", "Media Player",
                };

                var picked = new List<AppEntry>();
                var taken  = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var wanted in preferred)
                {
                    var match = _index.Apps.FirstOrDefault(
                        a => a.Name.Contains(wanted, StringComparison.CurrentCultureIgnoreCase) && taken.Add(a.Id));
                    if (match is not null) picked.Add(match);
                }

                foreach (var app in _index.Apps)
                {
                    if (picked.Count >= DefaultPins) break;
                    if (taken.Add(app.Id)) picked.Add(app);
                }

                group.Apps = picked.Select(ToPin).ToList();
            }

            Settings.PinnedGroups.Add(group);
            _settingsService.SaveDeferred();
        }

        private FrameworkElement BuildGroupContainer(PinnedGroup group, out int tilesAdded)
        {
            bool multiGroup = Settings.PinnedGroups.Count > 1;

            var container = new StackPanel { Margin = new Thickness(0, 0, 0, multiGroup ? 10 : 2) };

            var header = new Grid { Margin = new Thickness(6, 2, 6, 2) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameBox = new TextBox
            {
                Style    = (Style)FindResource("GroupNameBoxStyle"),
                Text     = group.Name,
                MinWidth = 70,
                Tag      = group,
            };
            nameBox.LostFocus += GroupName_LostFocus;
            nameBox.KeyDown   += GroupName_KeyDown;
            Grid.SetColumn(nameBox, 0);
            header.Children.Add(nameBox);

            var delete = new Button
            {
                Style   = (Style)FindResource("FlatButtonStyle"),
                ToolTip = "Remove group",
                Tag     = group,
                Padding = new Thickness(6, 3, 6, 3),
                Content = new TextBlock
                {
                    Style    = (Style)FindResource("GlyphStyle"),
                    Text     = "\uE711",
                    FontSize = 11,
                },
            };
            delete.Click += DeleteGroup_Click;
            Grid.SetColumn(delete, 2);
            header.Children.Add(delete);

            header.Visibility = multiGroup ? Visibility.Visible : Visibility.Collapsed;
            container.Children.Add(header);

            var wrap = new TileGrid
            {
                Columns   = Settings.PinnedColumns,
                Cell      = TileSize,
                MinHeight = TileSize,
            };

            var empty = new TextBlock
            {
                Text                = "Drag tiles here",
                FontSize            = 12,
                Foreground          = (Brush)FindResource("SubtextBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment   = VerticalAlignment.Center,
                IsHitTestVisible    = false,
            };

            // A panel with no brush of its own is invisible to hit testing, which is what left a
            // freshly made group impossible to drop onto: the drag never reached a handler at all.
            // The border fills that gap and gives every group a target wider than its tiles.
            var zone = new Border
            {
                Background      = Brushes.Transparent,
                BorderBrush     = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                CornerRadius    = new CornerRadius(8),
                Margin          = new Thickness(4, 2, 4, 4),
                Padding         = new Thickness(2),
                Child           = new Grid { Children = { wrap, empty } },
            };

            tilesAdded = 0;

            foreach (var pin in group.Apps.OrderBy(a => a.Order))
            {
                if (pin.IsFolder)
                {
                    var folder = ResolveFolder(pin);
                    if (folder.Apps.Count == 0) continue;

                    tilesAdded += folder.Apps.Count;

                    // A folder that lost all but one member to an uninstall is just that app again.
                    wrap.Children.Add(folder.Apps.Count == 1
                        ? BuildAppTile(folder.Apps[0])
                        : BuildFolderTile(folder));
                    continue;
                }

                if (pin is { Kind: PinKind.Directory, OpenInStart: true } && !string.IsNullOrWhiteSpace(pin.Path))
                {
                    var live = new LiveFolder
                    {
                        Path = pin.Path,
                        Name = string.IsNullOrWhiteSpace(pin.Name) ? LiveFolder.LabelFor(pin.Path) : pin.Name,
                    };
                    live.Refresh();

                    wrap.Children.Add(BuildLiveFolderTile(live));
                    tilesAdded++;
                    continue;
                }

                if (pin.IsLink)
                {
                    // Shown whether or not the target is there right now: a file on a drive that
                    // is not plugged in is still the user's pin, and opening it says what is wrong.
                    if (string.IsNullOrWhiteSpace(pin.Path)) continue;

                    var link = new PinnedLink { Name = pin.Name, Target = pin.Path, Kind = pin.Kind };
                    wrap.Children.Add(BuildLinkTile(link, pin.Size));
                    tilesAdded++;
                    continue;
                }

                var app = _index.Resolve(pin);
                if (app is null) continue;

                wrap.Children.Add(BuildAppTile(app, pin.Size));
                tilesAdded++;
            }

            container.Children.Add(zone);

            var panel = new GroupPanel(wrap, group, zone, empty);
            _groupPanels.Add(panel);
            UpdateEmptyState(panel);

            return container;
        }

        // ── Live folders ─────────────────────────────────────────────────────

        private static LiveFolder NewLiveFolder(string path, string? name = null)
        {
            var live = new LiveFolder
            {
                Path = path,
                Name = string.IsNullOrWhiteSpace(name) ? LiveFolder.LabelFor(path) : name,
            };
            live.Refresh();
            return live;
        }

        /// <summary>A folder on disk as a folder tile: the first four things in it, opening to show the rest.</summary>
        private Button BuildLiveFolderTile(LiveFolder live)
        {
            var tile = CreateTile(live, _ => BuildLiveFolderPreview(live), live.Name, live.Path);

            tile.Click += (_, _) => OpenLiveFolder(tile);
            tile.ContextMenuOpening += (_, e) => OpenLazyMenu(tile, e, () => BuildLiveFolderMenu(tile, live));

            return tile;
        }

        /// <summary>The same rounded square as an app folder's, with a folder glyph while it has nothing in it.</summary>
        private UIElement BuildLiveFolderPreview(LiveFolder live)
        {
            UIElement content;

            if (live.Items.Count == 0)
            {
                content = new TextBlock
                {
                    Style               = (Style)FindResource("GlyphStyle"),
                    Text                = Glyph.Folder,
                    FontSize            = 16,
                    Opacity             = live.Found ? 1 : 0.5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment   = VerticalAlignment.Center,
                };
            }
            else
            {
                var cells = new System.Windows.Controls.Primitives.UniformGrid { Rows = 2, Columns = 2 };
                foreach (var item in live.Items.Take(4))
                {
                    var icon = LinkIcon(item, 12);
                    if (icon is FrameworkElement element) element.Margin = new Thickness(1.5);
                    cells.Children.Add(icon);
                }
                content = cells;
            }

            return new Border
            {
                Width               = 36,
                Height              = 36,
                Padding             = new Thickness(3),
                CornerRadius        = new CornerRadius(7),
                Background          = (Brush)FindResource("SubtleFillBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment   = VerticalAlignment.Center,
                Child               = content,
            };
        }

        /// <summary>Re-renders a live folder's tile in place after its contents or its name changed.</summary>
        private void RefreshLiveFolderTile(Button tile)
        {
            if (tile.Tag is not LiveFolder live || tile.Content is not StackPanel stack) return;

            // Out and in, as for an app folder: a panel will not take a child into a slot still held.
            stack.Children.RemoveAt(0);
            stack.Children.Insert(0, BuildLiveFolderPreview(live));
            if (stack.Children[1] is TextBlock label) label.Text = live.Name;
        }

        /// <summary>
        /// Reads every live folder on the grid again as the menu opens, and redraws the tiles of
        /// those whose contents changed: one directory listing a live folder.
        /// </summary>
        private void RefreshLiveFolders()
        {
            if (_pinnedDirty) return;

            foreach (var tile in _groupPanels.SelectMany(p => p.Wrap.Children.OfType<Button>()))
                if (tile.Tag is LiveFolder live && live.Refresh()) RefreshLiveFolderTile(tile);
        }

        private void OpenLiveFolder(Button tile)
        {
            if (tile.Tag is not LiveFolder live) return;

            LogService.Try($"Opening {Describe(tile)}", () =>
            {
                if (live.Refresh()) RefreshLiveFolderTile(tile);

                _openFolderTile = tile;

                FolderNameBox.Text          = live.Name;
                FolderPopup.PlacementTarget = tile;

                FillLiveFolderPopup(live);
                FolderPopup.IsOpen = true;
            });
        }

        private void FillLiveFolderPopup(LiveFolder live)
        {
            FolderItems.Children.Clear();

            if (live.Items.Count == 0)
            {
                // In a tile's place, so the popup keeps its shape and says why it is empty.
                var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0.6 };
                stack.Children.Add(new TextBlock
                {
                    Style               = (Style)FindResource("GlyphStyle"),
                    Text                = Glyph.Folder,
                    FontSize            = 22,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin              = new Thickness(0, 14, 0, 0),
                });
                stack.Children.Add(TileLabel(live.Found ? "Empty" : "Not found"));
                FolderItems.Children.Add(stack);
                return;
            }

            foreach (var item in live.Items)
            {
                var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                stack.Children.Add(LinkIcon(item, 32));
                stack.Children.Add(TileLabel(item.Name));

                var member = new Button
                {
                    Style   = (Style)FindResource("AppTileStyle"),
                    ToolTip = item.Target,
                    Tag     = item,
                    Content = stack,
                };

                member.Click += (_, _) => { FolderPopup.IsOpen = false; Launch(item); };

                var menu = new ContextMenu();
                menu.Items.Add(MenuItemFor("Open", () => { FolderPopup.IsOpen = false; Launch(item); }, Glyph.Open));
                menu.Items.Add(MenuItemFor("Open file location", () =>
                {
                    FolderPopup.IsOpen = false;
                    _launcher.OpenFileLocation(item.Target);
                }, Glyph.Folder));
                GuardDeactivation(menu);
                member.ContextMenu = menu;

                FolderItems.Children.Add(member);
            }
        }

        private ContextMenu BuildLiveFolderMenu(Button tile, LiveFolder live)
        {
            var menu = new ContextMenu();

            menu.Items.Add(MenuItemFor("Open folder", () => OpenLiveFolder(tile), Glyph.Folder));
            menu.Items.Add(MenuItemFor("Open in File Explorer", () => _launcher.LaunchPath(live.Path), Glyph.Open));
            menu.Items.Add(MenuItemFor("Rename", () =>
            {
                OpenLiveFolder(tile);
                Dispatcher.InvokeAsync(() =>
                {
                    FolderNameBox.Focus();
                    FolderNameBox.SelectAll();
                }, DispatcherPriority.Input);
            }, Glyph.Rename));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItemFor("Open in File Explorer when clicked", () =>
                SwapTile(tile, BuildLinkTile(new PinnedLink { Name = live.Name, Target = live.Path, Kind = PinKind.Directory }))));
            menu.Items.Add(MenuItemFor("Unpin from Start", () =>
            {
                FolderPopup.IsOpen = false;
                UnpinTile(tile);
            }, Glyph.Unpin));

            GuardDeactivation(menu);
            return menu;
        }

        /// <summary>Puts <paramref name="replacement"/> in the slot <paramref name="tile"/> holds, and saves.</summary>
        private void SwapTile(Button tile, Button replacement)
        {
            var panel = PanelOf(tile);
            if (panel is null) return;

            if (ReferenceEquals(_openFolderTile, tile)) FolderPopup.IsOpen = false;

            int at = panel.Wrap.Children.IndexOf(tile);
            panel.Wrap.Children.RemoveAt(at);
            panel.Wrap.Children.Insert(at, replacement);
            SaveGroups();
        }

        /// <summary>Picks a folder and pins it to open in Start. One already pinned that way is left as it is.</summary>
        private void PinLiveFolderFromDialog()
        {
            _deactivateGuard++;
            string? picked = null;

            try
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Pin a folder to open in Start" };
                if (dialog.ShowDialog(this) == true) picked = dialog.FolderName;
            }
            finally { ReleaseDeactivationGuard(dismissIfFocusLost: false); }

            if (string.IsNullOrEmpty(picked)) return;

            EnsurePinnedBuilt();
            if (_groupPanels.Count == 0) return;

            bool already = _groupPanels.SelectMany(p => p.Wrap.Children.OfType<Button>())
                .Any(t => t.Tag is LiveFolder live && string.Equals(live.Path, picked, StringComparison.OrdinalIgnoreCase));
            if (already) return;

            _groupPanels[0].Wrap.Children.Add(BuildLiveFolderTile(NewLiveFolder(picked)));
            UpdateEmptyStates();
            SaveGroups();
            LogService.Info($"Pinned {picked} to open in Start.");

            if (!IsCompact) ShowView(View.Pinned, animate: true);
        }

        private AppFolder ResolveFolder(PinnedApp pin)
        {
            var folder = new AppFolder
            {
                Name = string.IsNullOrWhiteSpace(pin.Name) ? AppFolder.DefaultName : pin.Name
            };

            foreach (var child in (pin.Items ?? new List<PinnedApp>()).OrderBy(a => a.Order))
            {
                var app = _index.Resolve(child);
                if (app is not null) folder.Apps.Add(app);
            }

            return folder;
        }

        private static void UpdateEmptyState(GroupPanel panel) =>
            panel.Empty.Visibility = panel.Wrap.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        private void UpdateEmptyStates()
        {
            foreach (var panel in _groupPanels) UpdateEmptyState(panel);
        }

        // ── Tiles ────────────────────────────────────────────────────────────

        private Button BuildAppTile(AppEntry app, TileSpan span = TileSpan.Small)
        {
            var tile = CreateTile(app, size => AppIcon(app, size), app.Name, app.Name, span);

            tile.Click += (_, _) => Launch(app);
            tile.ContextMenuOpening += (_, e) => OpenLazyMenu(tile, e, () => BuildContextMenu(app, pinned: true, tile));

            return tile;
        }

        private Button BuildLinkTile(PinnedLink link, TileSpan span = TileSpan.Small)
        {
            string tooltip = link.Kind == PinKind.Setting ? link.Name : link.Target;
            var tile = CreateTile(link, size => LinkIcon(link, size), link.Name, tooltip, span);

            tile.Click += (_, _) => Launch(link);
            tile.ContextMenuOpening += (_, e) => OpenLazyMenu(tile, e, () => BuildLinkMenu(link, tile));

            return tile;
        }

        /// <summary>
        /// Builds a tile's menu on its first right-click rather than with the tile. Every grid
        /// build — which sits on the menu's opening path — used to allocate a menu per tile and ask
        /// the disk whether each target exists, for menus that are almost never opened.
        /// </summary>
        private static void OpenLazyMenu(Button tile, ContextMenuEventArgs e, Func<ContextMenu> build)
        {
            if (tile.ContextMenu is not null) return;

            var menu = build();
            tile.ContextMenu     = menu;
            menu.PlacementTarget = tile;
            menu.IsOpen          = true;
            e.Handled            = true;
        }

        /// <summary>The tile for whatever <paramref name="tag"/> holds, at <paramref name="span"/>.</summary>
        private Button? BuildTileFor(object tag, TileSpan span) => tag switch
        {
            AppEntry app     => BuildAppTile(app, span),
            PinnedLink link  => BuildLinkTile(link, span),
            AppFolder folder => BuildFolderTile(folder),
            LiveFolder live  => BuildLiveFolderTile(live),
            _                => null,
        };

        private Button BuildFolderTile(AppFolder folder)
        {
            var tile = CreateTile(folder, _ => BuildFolderPreview(folder), folder.Name, folder.Name);

            tile.Click += (_, _) => OpenFolder(tile);
            tile.ContextMenu = BuildFolderMenu(tile, folder);

            return tile;
        }

        /// <summary>A link's icon, or its glyph where it has none — a website, a Settings page — or none yet.</summary>
        private UIElement LinkIcon(PinnedLink link, double size)
        {
            var glyph = new TextBlock
            {
                Style    = (Style)FindResource("GlyphStyle"),
                Text     = link.Glyph,
                FontSize = Math.Round(size * 0.7),
            };
            glyph.SetBinding(VisibilityProperty, new Binding(nameof(PinnedLink.Icon))
            {
                Source    = link,
                Converter = (IValueConverter)FindResource("NullToVisible"),
            });

            var image = new Image { Width = size, Height = size };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            image.SetBinding(Image.SourceProperty, new Binding(nameof(PinnedLink.Icon)) { Source = link });

            return new Grid
            {
                Width               = size,
                Height              = size,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment   = VerticalAlignment.Center,
                Children            = { glyph, image },
            };
        }

        private static Image AppIcon(AppEntry app, double size)
        {
            var image = new Image
            {
                Width  = size,
                Height = size,
                VerticalAlignment   = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            };

            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            image.SetBinding(Image.SourceProperty, new Binding(nameof(AppEntry.Icon)) { Source = app });

            return image;
        }

        /// <summary>The Windows 11 folder glyph: the first four members tiled in one rounded square.</summary>
        private UIElement BuildFolderPreview(AppFolder folder)
        {
            var cells = new System.Windows.Controls.Primitives.UniformGrid { Rows = 2, Columns = 2 };

            foreach (var app in folder.Apps.Take(4))
            {
                var image = new Image { Stretch = Stretch.Uniform, Margin = new Thickness(1.5) };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                image.SetBinding(Image.SourceProperty, new Binding(nameof(AppEntry.Icon)) { Source = app });
                cells.Children.Add(image);
            }

            return new Border
            {
                Width               = 36,
                Height              = 36,
                Padding             = new Thickness(3),
                CornerRadius        = new CornerRadius(7),
                Background          = (Brush)FindResource("SubtleFillBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment   = VerticalAlignment.Center,
                Child               = cells,
            };
        }

        // The tile template's margin and padding, which the content of a bigger tile has to fit inside.
        private const double TileInsetX = 12;
        private const double TileInsetY = 18;

        /// <param name="visual">Builds the icon at the size, in DIPs, that the span calls for.</param>
        private Button CreateTile(object tag, Func<double, UIElement> visual, string label, string tooltip,
                                  TileSpan span = TileSpan.Small)
        {
            var (across, down) = TileGrid.CellsOf(span);
            double width  = across * TileSize;
            double height = down   * TileSize;

            UIElement content = span switch
            {
                TileSpan.Wide  => WideTileContent(visual(36), label, width, height),
                TileSpan.Large => LargeTileContent(visual(64), label, width, height),
                _              => SmallTileContent(visual(32), label),
            };

            var tile = new Button
            {
                Style   = (Style)FindResource("AppTileStyle"),
                Content = content,
                ToolTip = tooltip,
                Tag     = tag,
                Width   = width,
                Height  = height,
            };
            TileGrid.SetSpan(tile, span);

            tile.PreviewMouseLeftButtonDown += Tile_MouseDown;
            tile.PreviewMouseLeftButtonUp   += (_, _) => _draggedTile = null;
            tile.PreviewMouseMove           += Tile_MouseMove;

            return tile;
        }

        /// <summary>Icon over its name, centred: the Windows 11 tile, and the only shape a folder has.</summary>
        private static StackPanel SmallTileContent(UIElement icon, string label)
        {
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            stack.Children.Add(icon);
            stack.Children.Add(TileLabel(label));
            return stack;
        }

        /// <summary>Two cells across: the icon at the left and the name beside it, on up to two lines.</summary>
        private static Grid WideTileContent(UIElement icon, string label, double width, double height)
        {
            var grid = new Grid { Width = width - TileInsetX, Height = height - TileInsetY };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            if (icon is FrameworkElement element)
            {
                element.Margin              = new Thickness(10, 0, 12, 0);
                element.HorizontalAlignment = HorizontalAlignment.Left;
            }
            grid.Children.Add(icon);

            var text = new TextBlock
            {
                Text              = label,
                FontSize          = 12,
                TextWrapping      = TextWrapping.Wrap,
                TextTrimming      = TextTrimming.CharacterEllipsis,
                MaxHeight         = 34,   // two lines
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);

            return grid;
        }

        /// <summary>Two cells by two: a big icon in the middle and the name along the bottom.</summary>
        private static Grid LargeTileContent(UIElement icon, string label, double width, double height)
        {
            var grid = new Grid { Width = width - TileInsetX, Height = height - TileInsetY };
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            grid.Children.Add(icon);

            var text = new TextBlock
            {
                Text         = label,
                FontSize     = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin       = new Thickness(6, 0, 6, 2),
            };
            Grid.SetRow(text, 1);
            grid.Children.Add(text);

            return grid;
        }

        private static TextBlock TileLabel(string text) => new()
        {
            Text                = text,
            FontSize            = 11,
            TextAlignment       = TextAlignment.Center,
            TextTrimming        = TextTrimming.CharacterEllipsis,
            TextWrapping        = TextWrapping.NoWrap,
            MaxWidth            = TileSize - 12,
            Margin              = new Thickness(0, 6, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
        };

        /// <summary>Re-renders a folder tile in place after its contents or its name changed.</summary>
        private void RefreshFolderTile(Button tile)
        {
            if (tile.Tag is not AppFolder folder || tile.Content is not StackPanel stack) return;

            // Out and in rather than assigned over: a panel will not take a new child into a slot
            // its old one still holds, and renaming a folder threw on exactly that.
            stack.Children.RemoveAt(0);
            stack.Children.Insert(0, BuildFolderPreview(folder));
            if (stack.Children[1] is TextBlock label) label.Text = folder.Name;
            tile.ToolTip = folder.Name;
        }

        // ── Folders ──────────────────────────────────────────────────────────

        private void OpenFolder(Button tile)
        {
            if (tile.Tag is not AppFolder folder) return;

            LogService.Try($"Opening {Describe(tile)}", () =>
            {
                _openFolderTile = tile;

                FolderNameBox.Text          = folder.Name;
                FolderPopup.PlacementTarget = tile;

                FillFolderPopup(tile, folder);
                FolderPopup.IsOpen = true;
            });
        }

        private void FillFolderPopup(Button tile, AppFolder folder)
        {
            FolderItems.Children.Clear();

            foreach (var app in folder.Apps.ToList())
            {
                var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                stack.Children.Add(AppIcon(app, 32));
                stack.Children.Add(TileLabel(app.Name));

                var member = new Button
                {
                    Style   = (Style)FindResource("AppTileStyle"),
                    ToolTip = app.Name,
                    Tag     = app,
                    Content = stack,
                };

                member.Click += (_, _) => { FolderPopup.IsOpen = false; Launch(app); };

                // Rearranged by dragging, live, the same as the grid outside.
                member.PreviewMouseLeftButtonDown += Tile_MouseDown;
                member.PreviewMouseLeftButtonUp   += (_, _) => _draggedTile = null;
                member.PreviewMouseMove           += Tile_MouseMove;

                var menu = new ContextMenu();
                menu.Items.Add(MenuItemFor("Open", () => { FolderPopup.IsOpen = false; Launch(app); }, Glyph.Open));
                menu.Items.Add(new Separator());
                menu.Items.Add(MenuItemFor("Move out of folder", () => RemoveFromFolder(tile, folder, app, unpin: false)));
                menu.Items.Add(MenuItemFor("Unpin from Start",   () => RemoveFromFolder(tile, folder, app, unpin: true), Glyph.Unpin));
                GuardDeactivation(menu);
                member.ContextMenu = menu;

                FolderItems.Children.Add(member);
            }
        }

        private ContextMenu BuildFolderMenu(Button tile, AppFolder folder)
        {
            var menu = new ContextMenu();

            menu.Items.Add(MenuItemFor("Open folder", () => OpenFolder(tile), Glyph.Folder));
            menu.Items.Add(MenuItemFor("Rename", () =>
            {
                OpenFolder(tile);
                Dispatcher.InvokeAsync(() =>
                {
                    FolderNameBox.Focus();
                    FolderNameBox.SelectAll();
                }, DispatcherPriority.Input);
            }, Glyph.Rename));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItemFor("Ungroup", () =>
            {
                DissolveFolder(tile, folder);
                UpdateEmptyStates();
                SaveGroups();
            }));
            menu.Items.Add(MenuItemFor("Unpin folder from Start", () =>
            {
                FolderPopup.IsOpen = false;
                UnpinTile(tile);
            }, Glyph.Unpin));

            GuardDeactivation(menu);
            return menu;
        }

        /// <summary>
        /// Takes one app out of a folder, either back onto the grid beside it or off Start
        /// altogether. A folder left holding a single app stops being a folder, as in Windows.
        /// </summary>
        private void RemoveFromFolder(Button folderTile, AppFolder folder, AppEntry app, bool unpin)
        {
            if (!folder.Apps.Remove(app)) return;

            var panel = PanelOf(folderTile);

            if (!unpin && panel is not null)
            {
                int at = panel.Wrap.Children.IndexOf(folderTile) + 1;
                panel.Wrap.Children.Insert(at, BuildAppTile(app));
            }

            if (folder.Apps.Count <= 1)
            {
                DissolveFolder(folderTile, folder);
            }
            else
            {
                RefreshFolderTile(folderTile);
                if (FolderPopup.IsOpen && ReferenceEquals(_openFolderTile, folderTile))
                    FillFolderPopup(folderTile, folder);
            }

            UpdateEmptyStates();
            SaveGroups();
        }

        /// <summary>Replaces a folder tile with plain tiles for everything that was inside it.</summary>
        private void DissolveFolder(Button folderTile, AppFolder folder)
        {
            if (ReferenceEquals(_openFolderTile, folderTile)) FolderPopup.IsOpen = false;

            var panel = PanelOf(folderTile);
            if (panel is null) return;

            int at = panel.Wrap.Children.IndexOf(folderTile);
            panel.Wrap.Children.RemoveAt(at);

            foreach (var app in folder.Apps)
                panel.Wrap.Children.Insert(at++, BuildAppTile(app));
        }

        private void FolderName_LostFocus(object sender, RoutedEventArgs e) => CommitFolderName();

        private void FolderName_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                CommitFolderName();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                if (_openFolderTile?.Tag is AppFolder folder) FolderNameBox.Text = folder.Name;
                if (_openFolderTile?.Tag is LiveFolder live)  FolderNameBox.Text = live.Name;
                FolderPopup.IsOpen = false;
                e.Handled = true;
            }
        }

        private void CommitFolderName()
        {
            if (_openFolderTile?.Tag is LiveFolder live)
            {
                string typed = FolderNameBox.Text.Trim();
                if (typed.Length == 0) typed = LiveFolder.LabelFor(live.Path);
                if (typed == live.Name) return;

                live.Name = typed;
                RefreshLiveFolderTile(_openFolderTile);
                SaveGroups();
                return;
            }

            if (_openFolderTile?.Tag is not AppFolder folder) return;

            string name = FolderNameBox.Text.Trim();
            if (name.Length == 0) name = AppFolder.DefaultName;
            if (name == folder.Name) return;

            folder.Name = name;
            RefreshFolderTile(_openFolderTile);
            SaveGroups();
        }

        private void FolderPopup_Opened(object sender, EventArgs e) => _deactivateGuard++;

        private void FolderPopup_Closed(object sender, EventArgs e)
        {
            CommitFolderName();
            _openFolderTile = null;
            ReleaseDeactivationGuard();
        }

        // ── Group editing ────────────────────────────────────────────────────

        // ── Adding to the grid ───────────────────────────────────────────────

        private void AddMenu_Click(object sender, RoutedEventArgs e)
        {
            var menu = new ContextMenu();

            menu.Items.Add(MenuItemFor("New group",        () => NewGroup_Click(sender, e), ""));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItemFor("Pin a website…",   OpenWebPin,                       ""));
            menu.Items.Add(MenuItemFor("Pin a file…",      () => PinFromDialog(folder: false), ""));
            menu.Items.Add(MenuItemFor("Pin a folder…",    () => PinFromDialog(folder: true),  ""));
            menu.Items.Add(MenuItemFor("Pin a folder to open in Start…", PinLiveFolderFromDialog, Glyph.Folder));

            GuardDeactivation(menu);

            // From the + button, under it; from a right-click on the grid (Compact has no
            // header to put the button in), where the pointer is.
            bool fromButton = ReferenceEquals(sender, AddButton);
            menu.PlacementTarget = fromButton ? AddButton : PinnedScroll;
            menu.Placement       = fromButton ? PlacementMode.Bottom : PlacementMode.MousePoint;
            menu.IsOpen          = true;
        }

        /// <summary>A right-click on the grid itself, between the tiles, offers what + does.</summary>
        private void PinnedArea_RightClick(object sender, MouseButtonEventArgs e)
        {
            // Tiles, group names and the Recommended rows have menus of their own.
            if (FindAncestor<ButtonBase>(e.OriginalSource as DependencyObject) is not null) return;
            if (FindAncestor<TextBox>(e.OriginalSource as DependencyObject) is not null) return;

            AddMenu_Click(PinnedScroll, e);
            e.Handled = true;
        }

        private void OpenWebPin()
        {
            WebPinBox.Text  = string.Empty;

            // Hung off the + button while it is on show, and over the grid when it is not.
            bool header = PinnedHeader.Visibility == Visibility.Visible;
            WebPinPopup.PlacementTarget  = header ? AddButton : PinnedScroll;
            WebPinPopup.Placement        = header ? PlacementMode.Bottom : PlacementMode.Center;
            WebPinPopup.HorizontalOffset = header ? -230 : 0;
            WebPinPopup.IsOpen = true;

            Dispatcher.InvokeAsync(() => WebPinBox.Focus(), DispatcherPriority.Input);
        }

        private void WebPinPopup_Opened(object sender, EventArgs e) => _deactivateGuard++;

        private void WebPinPopup_Closed(object sender, EventArgs e)
        {
            ReleaseDeactivationGuard();
            if (IsMenuOpen) FocusSearchBox();
        }

        private void WebPinBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            var link = PinnedLink.ForWebsite(WebPinBox.Text);

            WebPinHint.Text = WebPinBox.Text.Trim().Length == 0 ? "Type an address, such as github.com"
                            : link is null                      ? "That does not look like a web address."
                            :                                     $"Pins {link.Target}";
        }

        private void WebPinBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                WebPinPopup.IsOpen = false;
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if (PinnedLink.ForWebsite(WebPinBox.Text) is not { } link) return;

                WebPinPopup.IsOpen = false;
                PinLink(link);
            }
        }

        /// <summary>
        /// Picks a file or folder to pin. The dialog belongs to the menu, so a click inside it is a
        /// click on one of our own windows and the menu stays up behind it.
        /// </summary>
        private void PinFromDialog(bool folder)
        {
            _deactivateGuard++;
            string? picked = null;

            try
            {
                if (folder)
                {
                    var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Pin a folder to Start" };
                    if (dialog.ShowDialog(this) == true) picked = dialog.FolderName;
                }
                else
                {
                    // Shortcuts are what is being pinned, not what they point at.
                    var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Pin a file to Start", DereferenceLinks = false };
                    if (dialog.ShowDialog(this) == true) picked = dialog.FileName;
                }
            }
            finally { ReleaseDeactivationGuard(dismissIfFocusLost: false); }

            if (string.IsNullOrEmpty(picked)) return;

            // A program picked this way is better pinned as the app it is, where the index knows it.
            if (!folder && _index.FindByPath(picked) is { } app) PinApp(app);
            else                                                 PinLink(PinnedLink.ForPath(picked));
        }

        private void RecentFile_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (sender is not Button { Tag: RecentFileEntry entry } button) return;

            // Built afresh each time, since whether it is pinned can change between one and the next.
            var menu = entry.App is { } app
                ? BuildContextMenu(app, pinned: false, button)
                : BuildContextMenu(null, pinned: false, button, entry.TargetPath, PinnedLink.ForPath(entry.TargetPath, entry.Name));

            button.ContextMenu   = menu;
            menu.PlacementTarget = button;
            menu.IsOpen          = true;
            e.Handled            = true;
        }

        private void NewGroup_Click(object sender, RoutedEventArgs e)
        {
            Settings.PinnedGroups.Add(new PinnedGroup
            {
                Name  = "New group",
                Order = Settings.PinnedGroups.Count,
            });
            _settingsService.SaveDeferred();
            RebuildPinnedView();
        }

        private void DeleteGroup_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: PinnedGroup group }) return;
            if (Settings.PinnedGroups.Count <= 1) return;

            // The tiles, not the saved list, are what the user has been rearranging, and this is
            // about to move some of them between groups: write the grid back before reading it.
            SaveGroups();

            var target = Settings.PinnedGroups.Where(g => g != group).OrderBy(g => g.Order).First();
            int next   = target.Apps.Count;

            foreach (var app in group.Apps)
            {
                app.Order = next++;
                target.Apps.Add(app);
            }

            Settings.PinnedGroups.Remove(group);

            var ordered = Settings.PinnedGroups.OrderBy(g => g.Order).ToList();
            for (int i = 0; i < ordered.Count; i++) ordered[i].Order = i;

            _settingsService.SaveDeferred();
            RebuildPinnedView();
        }

        private void GroupName_LostFocus(object sender, RoutedEventArgs e)
        {
            if (sender is not TextBox { Tag: PinnedGroup group } box) return;
            group.Name = box.Text.Trim();
            _settingsService.SaveDeferred();
        }

        private void GroupName_KeyDown(object sender, KeyEventArgs e)
        {
            if (sender is not TextBox box) return;

            if (e.Key == Key.Enter)
            {
                box.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                if (box.Tag is PinnedGroup group) box.Text = group.Name;
                Keyboard.ClearFocus();
                e.Handled = true;
            }
        }

        // ── Drag: reorder, move between groups, merge into folders ───────────
        // The drag itself lives in StartMenuWindow.Drag.cs; what follows is what it shares.

        /// <summary>Names a tile for the log without assuming it resolved to anything.</summary>
        private static string Describe(Button tile) => tile.Tag switch
        {
            AppEntry app     => $"app '{app.Name}' ({app.Id})",
            AppFolder folder => $"folder '{folder.Name}' ({folder.Apps.Count} apps)",
            PinnedLink link  => $"{link.Kind.ToString().ToLowerInvariant()} '{link.Name}' ({link.Target})",
            LiveFolder live  => $"live folder '{live.Name}' ({live.Path}, {live.Items.Count} items)",
            _                => "unknown tile",
        };

        /// <summary>
        /// The tile a drop would merge into, or null when the drop should reorder instead. Only the
        /// middle of a tile merges; its edges stay reserved for dropping between tiles, so dragging
        /// across a full row does not sweep every app it passes into a folder.
        /// </summary>
        private static Button? MergeTarget(Point position, Panel wrap, Button source)
        {
            // Folders nest one level deep, as in Windows: a folder tile can be reordered, but not
            // dropped inside another folder.
            if (source.Tag is not AppEntry) return null;

            int index = TileIndexAt(position, wrap, out double localX);
            if (index < 0) return null;

            if (wrap.Children[index] is not Button tile || ReferenceEquals(tile, source)) return null;
            if (tile.Tag is not (AppEntry or AppFolder)) return null;

            double width = tile.ActualWidth;
            return localX > width * MergeEdge && localX < width * (1 - MergeEdge) ? tile : null;
        }

        /// <summary>Drops an app onto another: onto a folder it joins it, onto an app it makes one.</summary>
        private void MergeTiles(Button source, Button target)
        {
            if (source.Tag is not AppEntry app) return;

            PanelOf(source)?.Wrap.Children.Remove(source);

            if (target.Tag is AppFolder folder)
            {
                if (!folder.Apps.Contains(app)) folder.Apps.Add(app);
                RefreshFolderTile(target);

                if (FolderPopup.IsOpen && ReferenceEquals(_openFolderTile, target))
                    FillFolderPopup(target, folder);
            }
            else if (target.Tag is AppEntry existing)
            {
                var created = new AppFolder();
                created.Apps.Add(existing);
                created.Apps.Add(app);

                var panel = PanelOf(target);
                if (panel is null) return;

                int at = panel.Wrap.Children.IndexOf(target);
                panel.Wrap.Children.RemoveAt(at);
                panel.Wrap.Children.Insert(at, BuildFolderTile(created));
            }

            UpdateEmptyStates();
            SaveGroups();
        }

        private GroupPanel? PanelOf(Button tile) =>
            _groupPanels.FirstOrDefault(p => p.Wrap.Children.Contains(tile));

        private static int TileIndexAt(Point position, Panel panel, out double localX)
        {
            localX = 0;

            for (int i = 0; i < panel.Children.Count; i++)
            {
                var child  = (UIElement)panel.Children[i];
                var origin = child.TransformToAncestor(panel).Transform(new Point(0, 0));

                if (new Rect(origin, child.RenderSize).Contains(position))
                {
                    localX = position.X - origin.X;
                    return i;
                }
            }

            return -1;
        }

        // ── Drop feedback ────────────────────────────────────────────────────

        private void ShowDropFeedback(Border zone, Button? merge)
        {
            if (!ReferenceEquals(_dropZone, zone))
            {
                if (_dropZone is not null) _dropZone.BorderBrush = Brushes.Transparent;

                _dropZone = zone;
                zone.BorderBrush = (Brush)FindResource("AccentBrush");
            }

            if (ReferenceEquals(_mergeTarget, merge)) return;

            _mergeTarget?.ClearValue(BackgroundProperty);
            _mergeTarget = merge;
            _mergeTarget?.SetValue(BackgroundProperty, FindResource("AccentSubtleBrush"));
        }

        private void ClearDropFeedback()
        {
            if (_dropZone is not null) _dropZone.BorderBrush = Brushes.Transparent;
            _dropZone = null;

            _mergeTarget?.ClearValue(BackgroundProperty);
            _mergeTarget = null;
        }

        // ── Persistence ──────────────────────────────────────────────────────

        private static PinnedApp ToPin(AppEntry app, int order) => new()
        {
            Id    = app.Id,
            Name  = app.Name,
            Path  = app.FilePath ?? string.Empty,
            Order = order,
        };

        private static PinnedApp ToPin(PinnedLink link, int order) => new()
        {
            Kind  = link.Kind,
            Name  = link.Name,
            Path  = link.Target,
            Order = order,
        };

        private void SaveGroups()
        {
            // The panels are the source of truth only once they faithfully mirror the settings.
            // Writing back a grid that never resolved would silently erase the user's pins.
            if (_pinnedDirty || _groupPanels.Count == 0) return;

            for (int g = 0; g < _groupPanels.Count; g++)
            {
                var panel = _groupPanels[g];
                panel.Data.Order = g;
                panel.Data.Apps.Clear();

                for (int i = 0; i < panel.Wrap.Children.Count; i++)
                {
                    switch (panel.Wrap.Children[i])
                    {
                        case Button { Tag: AppEntry app } tile:
                            var pin = ToPin(app, i);
                            pin.Size = TileGrid.GetSpan(tile);
                            panel.Data.Apps.Add(pin);
                            break;

                        case Button { Tag: PinnedLink link } tile:
                            var linkPin = ToPin(link, i);
                            linkPin.Size = TileGrid.GetSpan(tile);
                            panel.Data.Apps.Add(linkPin);
                            break;

                        case Button { Tag: LiveFolder live }:
                            panel.Data.Apps.Add(new PinnedApp
                            {
                                Kind        = PinKind.Directory,
                                Name        = live.Name,
                                Path        = live.Path,
                                Order       = i,
                                OpenInStart = true,
                            });
                            break;

                        case Button { Tag: AppFolder folder }:
                            panel.Data.Apps.Add(new PinnedApp
                            {
                                Name  = folder.Name,
                                Order = i,
                                Items = folder.Apps.Select(ToPin).ToList(),
                            });
                            break;
                    }
                }
            }

            _settingsService.SaveDeferred();

            // Whichever way a pin changed — the row's button, a right-click — the rows say so.
            if (_view == View.Search) MarkPinned(_searchResults);
        }


        // ── View switching ───────────────────────────────────────────────────

        // ── Expanding into All apps (Compact) ───────────────────────────────

        private const double ExpandMs   = 260;
        private const double CollapseMs = 240;
        private const double FadeOutMs  = 90;
        private const double FadeInMs   = 170;

        /// <summary>True from the first fade to the last; the handle ignores clicks meanwhile.</summary>
        private bool _transitioning;

        private bool IsExpanded => _lastNonSearchView == View.AllApps;

        private void ExpandHandle_Click(object sender, RoutedEventArgs e)
        {
            if (_transitioning) return;

            // A search in progress is set aside; the handle always means "the other view".
            if (SearchBox.Text.Length > 0) SearchBox.Text = string.Empty;

            if (IsExpanded) CollapseToPinned();
            else            ExpandToAllApps();

            FocusSearchBox();
        }

        /// <summary>
        /// Opens All apps in three steps that never overlap: the pins fade out, the window grows
        /// upward — its bottom edge staying put over the taskbar — and then the tiles fade in.
        /// <para>
        /// Kept apart on purpose. While a window is being resized Windows can put the frame before
        /// alongside the one after, and with icons being drawn through the resize that read as two
        /// menus at once, the old icons still showing under the new. With the icons already gone
        /// before the size changes, and the new ones held back until it has stopped, all that is on
        /// screen during the resize is the frame itself — search box, handle, footer — which looks
        /// the same at every size.
        /// </para>
        /// </summary>
        private void ExpandToAllApps()
        {
            if (_view == View.AllApps || _transitioning) return;

            LogService.Debug("Expanding into All apps.");

            // Lay the tiles out now, unseen, while the pins fade: left to the moment of the switch,
            // a first opening built every tile in one frame, mid-animation, and the growth stalled.
            BindAllAppsGrid();
            AllAppsList.Visibility       = Visibility.Collapsed;
            AllAppsGridScroll.Visibility = Visibility.Visible;
            AppsLetterPicker.Visibility  = Visibility.Collapsed;
            if (AllAppsView.Visibility == Visibility.Collapsed) AllAppsView.Visibility = Visibility.Hidden;

            RotateChevron(180);
            ExpandLabel.Text = "Pinned";

            TransitionTo(View.AllApps, targetHeight: () => MaxHeightDip, ExpandMs);
        }

        /// <summary>
        /// The reverse, in the same three steps. The height to settle at is measured once the pins
        /// are laid out again, still invisible, so the menu lands exactly on them.
        /// </summary>
        private void CollapseToPinned()
        {
            if (_view == View.Pinned || _transitioning) return;

            LogService.Debug("Collapsing back to Pinned.");

            RotateChevron(0);
            ExpandLabel.Text = "All apps";

            TransitionTo(View.Pinned,
                         targetHeight: PinnedHeightDip,
                         CollapseMs);
        }

        /// <summary>
        /// Fade the current view out; switch to <paramref name="target"/> while nothing is showing;
        /// resize to <paramref name="targetHeight"/>; fade the new view in. Each step starts when
        /// the one before has finished.
        /// </summary>
        private void TransitionTo(View target, Func<double> targetHeight, double slideMs)
        {
            _transitioning = true;
            ClosePowerTray();

            var outgoing = ViewElement(_view);
            var span     = TimeSpan.FromMilliseconds(FadeOutMs);

            // The footer goes with the content: through the slide it is either behind the taskbar
            // or nowhere near where it will end up, so it is only shown once the menu has settled.
            Footer.BeginAnimation(OpacityProperty, new DoubleAnimation(Footer.Opacity, 0, span)
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            });

            var fadeOut = new DoubleAnimation(outgoing.Opacity, 0, span)
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };

            // Completed is raised inside a render pass, and what follows resizes the window.
            fadeOut.Completed += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Send, (Action)(() =>
            {
                if (_state is not (State.Open or State.Opening)) { _transitioning = false; return; }

                // Switched while the old view is invisible and the new one is held at zero.
                var incoming = ViewElement(target);
                ShowView(target, animate: false);
                incoming.BeginAnimation(OpacityProperty, null);
                incoming.Opacity = 0;

                // The outgoing view is collapsed now; leave it ready to be shown at full opacity.
                outgoing.BeginAnimation(OpacityProperty, null);
                outgoing.Opacity = 1;

                UpdateLayout();

                double toDip = targetHeight();

                void Finish()
                {
                    _transitioning = false;
                    if (_state is not (State.Open or State.Opening)) return;

                    FadeIn(incoming);
                    FadeIn(Footer);
                }

                // With the taskbar along the top there is nothing for the extra height to hide
                // behind below the menu; with nothing on show but the frame, it simply changes size.
                if (_taskbarOnTop)
                {
                    SetHeight(toDip);
                    Finish();
                    return;
                }

                int fromPx = _heightPx;
                int toPx   = HeightPxFor(toDip);

                if (toPx >= fromPx)
                {
                    // Growing: take the full height at once, pushed down by the difference so the
                    // top edge does not move and the new part sits hidden behind the taskbar; then
                    // slide the whole menu up into place.
                    _heightDip = toDip;
                    _slidePx   = toPx - fromPx;
                    PositionWindow();

                    // The rest of the way is a pure move — no resizing, so nothing to ghost — and the
                    // tiles and footer can come up with it rather than after it.
                    FadeIn(incoming);
                    FadeIn(Footer);

                    // Eased in as well as out: a fast start moved strips further in one frame than
                    // the taskbar is tall, and they came out from behind it before being painted.
                    SlideTo(0, slideMs, EaseInOut, () => _transitioning = false, fromOffscreen: true, accelMs: 70);
                }
                else
                {
                    // Shrinking: slide down until only the new height still shows above the
                    // taskbar, then drop the hidden part in one resize, which moves nothing on screen.
                    SlideTo(fromPx - toPx, slideMs, EaseInOut, () =>
                    {
                        _heightDip = toDip;
                        _slidePx   = 0;
                        PositionWindow();
                        Finish();
                    });
                }
            }));

            outgoing.BeginAnimation(OpacityProperty, fadeOut);
        }

        private static void FadeIn(UIElement element) =>
            element.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(FadeInMs))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });

        /// <summary>The window height, in physical pixels, that <paramref name="dip"/> comes to on this monitor.</summary>
        private int HeightPxFor(double dip) =>
            Math.Min((int)Math.Round(dip * _scale), Math.Max(320, _workHeightPx - _gapPx));

        private FrameworkElement ViewElement(View view) => view switch
        {
            View.AllApps => AllAppsView,
            View.Search  => SearchView,
            _            => PinnedView,
        };

        private void RotateChevron(double angle) =>
            ExpandChevronRotate.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(angle, TimeSpan.FromMilliseconds(ExpandMs))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
                });

        private void ShowAllApps_Click(object sender, RoutedEventArgs e)
        {
            if (IsCompact)
            {
                ExpandToAllApps();
                return;
            }

            if (Settings.AllAppsStyle == AllAppsMode.Flyout)
            {
                ToggleAllAppsFlyout();
                return;
            }

            ShowView(View.AllApps, animate: true);

            // A menu fitted to a couple of rows of pins would show All apps through a slot; the
            // page gets the full height, and Back fits the menu to the pins again.
            SetHeight(MaxHeightDip);
        }

        private void ShowPinned_Click(object sender, RoutedEventArgs e)
        {
            if (IsCompact)
            {
                CollapseToPinned();
                return;
            }

            ShowView(View.Pinned, animate: true);
            _ = Dispatcher.InvokeAsync(FitHeightToContent, DispatcherPriority.Loaded);
        }

        // ── Layout ───────────────────────────────────────────────────────────

        private bool IsCompact => Settings.Layout == MenuLayout.Compact;

        /// <summary>
        /// Compact drops the account from the footer and spreads the remaining buttons across its
        /// width; Standard puts the account back on the left with the buttons grouped at the right.
        /// </summary>
        private void ApplyLayoutMode()
        {
            bool compact = IsCompact;

            // Without the account the buttons spread across the whole footer, as in Compact.
            bool spread = compact || !Settings.ShowAccount;

            UserButton.Visibility = spread ? Visibility.Collapsed : Visibility.Visible;

            // Collapsed rather than hidden, so the footer's even spacing closes over the gap.
            WindowsStartButton.Visibility = Settings.ShowWindowsStartButton ? Visibility.Visible : Visibility.Collapsed;
            RebuildFooterPlaces();

            Grid.SetColumn(FooterIcons, spread ? 0 : 1);
            Grid.SetColumnSpan(FooterIcons, spread ? 2 : 1);
            FooterIcons.HorizontalAlignment = spread ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
            FooterGrid.Margin = spread ? new Thickness(10, 6, 10, 6) : new Thickness(16, 7, 12, 7);

            AppsLetterButton.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;

            // Compact reaches All apps from the handle at the top, and leaves it the same way.
            ExpandHandle.Visibility      = compact ? Visibility.Visible   : Visibility.Collapsed;
            AllAppsButton.Visibility     = compact ? Visibility.Collapsed : Visibility.Visible;
            AllAppsBackButton.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;

            // With All apps on the handle and Add on a right-click, the header would only be the
            // word "Pinned" over the pins.
            PinnedHeader.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;

            ApplySearchPosition(compact);
            ApplyRecommendedPlacement();
            ApplyPinnedPaging();
            Resources["RecommendedPreview"] = Settings.RecommendedPreview;

            if (!compact)
            {
                AllAppsGridScroll.Visibility = Visibility.Collapsed;
                AppsLetterPicker.Visibility  = Visibility.Collapsed;
            }
        }

        /// <summary>
        /// Swaps the search row and the content between the two middle rows of the menu, so the
        /// box sits either under the top edge or just above the footer, by the taskbar.
        /// </summary>
        private void ApplySearchPosition(bool compact)
        {
            bool bottom = Settings.SearchPosition == SearchPosition.Bottom;

            Grid.SetRow(SearchRow,   bottom ? 2 : 1);
            Grid.SetRow(ContentArea, bottom ? 1 : 2);
            MenuContent.RowDefinitions[1].Height = bottom ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
            MenuContent.RowDefinitions[2].Height = bottom ? GridLength.Auto : new GridLength(1, GridUnitType.Star);

            SearchRow.Margin = (bottom, compact) switch
            {
                (true, _)      => new Thickness(20, 6, 20, 10),
                (false, true)  => new Thickness(20, 8, 20, 8),
                (false, false) => new Thickness(20, 18, 20, 8),
            };

            // At the bottom the content starts at the top edge, or at the handle; give it room.
            ContentArea.Margin = bottom && !compact ? new Thickness(0, 14, 0, 0) : new Thickness(0);
        }

        // ── All apps as tiles (Compact) ──────────────────────────────────────

        private const string Letters = "#ABCDEFGHIJKLMNOPQRSTUVWXYZ";

        private bool _allAppsPrepared;

        private void StartPrepareTimer()
        {
            var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(350) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                PrepareAllAppsGrid();
            };
            timer.Start();
        }

        /// <summary>
        /// Builds and lays out the All apps tiles ahead of time, invisibly, so expanding never has
        /// to. Measured: building every tile took one frame of nearly 200ms, and landing inside the
        /// expansion it was the whole of the stutter — the resizing itself runs at under 20ms a
        /// frame. Done once per index, while the menu is up and idle (a hidden window would leave
        /// the scroller with an empty viewport), and only for the Compact layout that uses it.
        /// </summary>
        private void PrepareAllAppsGrid()
        {
            if (_state != State.Open || _view == View.AllApps) return;
            BuildAllAppsTiles();
        }

        /// <summary>The work of <see cref="PrepareAllAppsGrid"/>, for a shown window, open or warming up.</summary>
        private void BuildAllAppsTiles()
        {
            if (_allAppsPrepared || !IsCompact || !_index.IsLoaded) return;

            _allAppsPrepared = true;
            var clock = Stopwatch.StartNew();

            BindAllAppsGrid();
            AllAppsList.Visibility       = Visibility.Collapsed;
            AllAppsGridScroll.Visibility = Visibility.Visible;

            // Hidden still lays out, and is neither drawn nor hit-tested.
            if (AllAppsView.Visibility == Visibility.Collapsed) AllAppsView.Visibility = Visibility.Hidden;
            UpdateLayout();

            LogService.Debug($"All apps tiles prepared in {clock.ElapsedMilliseconds}ms.");
        }

        /// <summary>Shares the list's grouped view; bound only once the page is first shown.</summary>
        private void BindAllAppsGrid()
        {
            if (AllAppsList.ItemsSource is null && _index.IsLoaded) BindAllAppsList();

            if (AllAppsList.ItemsSource is { } view && !ReferenceEquals(AllAppsGrid.ItemsSource, view))
                AllAppsGrid.ItemsSource = view;
        }

        private void AllAppsTile_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: AppEntry app }) Launch(app);
        }

        private void AllAppsTile_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (sender is not Button { Tag: AppEntry app } tile || tile.ContextMenu is not null) return;

            var menu = BuildContextMenu(app, pinned: false, tile);
            tile.ContextMenu     = menu;
            menu.PlacementTarget = tile;
            menu.IsOpen          = true;
            e.Handled            = true;
        }

        private void AppsLetterPicker_Toggle(object sender, RoutedEventArgs e)
        {
            if (AppsLetterPicker.Visibility == Visibility.Visible)
            {
                AppsLetterPicker.Visibility = Visibility.Collapsed;
                return;
            }

            if (AppsLetterGrid.Children.Count == 0)
            {
                foreach (char c in Letters)
                {
                    var letter = c.ToString();
                    var button = new Button
                    {
                        Style     = (Style)FindResource("FlatButtonStyle"),
                        Content   = letter,
                        FontSize  = 15,
                        Width     = 44,
                        Height    = 40,
                        Padding   = new Thickness(0),
                        Focusable = false,
                        HorizontalContentAlignment = HorizontalAlignment.Center,
                        VerticalContentAlignment   = VerticalAlignment.Center,
                    };
                    button.Click += (_, _) => JumpToLetter(letter);
                    AppsLetterGrid.Children.Add(button);
                }
            }

            var present = new HashSet<string>(_index.Apps.Select(a => a.FirstLetter), StringComparer.Ordinal);
            foreach (Button button in AppsLetterGrid.Children)
            {
                bool any = present.Contains((string)button.Content);
                button.IsEnabled = any;
                button.Opacity   = any ? 1.0 : 0.3;
            }

            AppsLetterPicker.Visibility = Visibility.Visible;
        }

        /// <summary>Scrolls the tiles so <paramref name="letter"/>'s heading sits at the top.</summary>
        private void JumpToLetter(string letter)
        {
            AppsLetterPicker.Visibility = Visibility.Collapsed;

            var first = _index.Apps.FirstOrDefault(a => a.FirstLetter == letter);
            if (first is null || AllAppsGrid.ItemContainerGenerator.ContainerFromItem(first) is not FrameworkElement tile) return;
            if (AllAppsGridScroll.Content is not Visual content) return;

            // The tile's own top, less its heading above it.
            const double HeadingHeight = 38;
            double y = tile.TransformToAncestor(content).Transform(new Point(0, 0)).Y;
            AllAppsGridScroll.ScrollToVerticalOffset(Math.Max(0, y - HeadingHeight));
        }

        private void ShowView(View view, bool animate)
        {
            // A page left over from before the setting changed.
            if (view == View.AllApps && !IsCompact && Settings.AllAppsStyle == AllAppsMode.Flyout) view = View.Pinned;

            if (view == View.AllApps)
            {
                bool tiles = IsCompact;
                AllAppsList.Visibility       = tiles ? Visibility.Collapsed : Visibility.Visible;
                AllAppsGridScroll.Visibility = tiles ? Visibility.Visible   : Visibility.Collapsed;
                AppsLetterPicker.Visibility  = Visibility.Collapsed;
                if (tiles) BindAllAppsGrid();
            }

            var previous = _view;

            _view = view;
            if (view != View.Search) _lastNonSearchView = view;

            SetVisible(PinnedView,  view == View.Pinned,  animate);
            SetVisible(AllAppsView, view == View.AllApps, animate);
            SetVisible(SearchView,  view == View.Search,  animate);

            if (view == View.Pinned) EnsurePinnedBuilt();

            // The height can only be dragged for Pinned; the other views take the maximum.
            ResizeGrip.IsHitTestVisible = view == View.Pinned;

            // The height was fitted to the pinned grid when the menu opened. A short grid left the
            // results list a sliver with nothing visible in it, so a search gets the full height,
            // and the grid gets its own fit back when the search is cleared.
            if (view != previous && IsMenuOpen && !_transitioning)
            {
                if (view == View.Search)
                {
                    SetHeight(MaxHeightDip);
                }
                else if (previous == View.Search)
                {
                    UpdateLayout();
                    FitHeightToContent();
                }
            }

            // Nothing should look pre-picked when the list is merely being shown; arrow keys still
            // start from the top because MoveSelection clamps up from an empty selection.
            if (view == View.AllApps) AllAppsList.SelectedIndex = -1;
        }

        private static void SetVisible(FrameworkElement element, bool visible, bool animate)
        {
            if (!visible)
            {
                element.Visibility = Visibility.Collapsed;
                return;
            }

            if (element.Visibility == Visibility.Visible) return;

            element.Visibility = Visibility.Visible;

            if (!animate)
            {
                element.BeginAnimation(OpacityProperty, null);
                element.Opacity = 1;
                return;
            }

            element.Opacity = 0;
            element.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(110))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
        }

        // ── All apps panel ───────────────────────────────────────────────────

        private const double AllAppsFlyoutWidthDip = 320;
        private const double AllAppsFlyoutGapDip   = 8;

        private AllAppsFlyout? _allAppsFlyout;

        private bool IsAllAppsFlyoutOpen => _allAppsFlyout?.IsShown == true;

        private AllAppsFlyout EnsureAllAppsFlyout()
        {
            if (_allAppsFlyout is not null) return _allAppsFlyout;

            var flyout = new AllAppsFlyout { Owner = this };

            flyout.AppInvoked       += (_, app) => Launch(app);
            flyout.CloseRequested   += (_, _)   => CloseAllAppsFlyout();
            flyout.ContextRequested += (_, request) =>
            {
                var menu = BuildContextMenu(request.App, pinned: false, request.Row);
                menu.PlacementTarget = request.Row;
                menu.Placement       = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
                menu.IsOpen          = true;
            };

            flyout.ApplyComposition(_theme.IsDark, _shapeCorners ? BackdropMode.Solid : Settings.Backdrop, _theme.WindowBorderColorRef);
            flyout.SetApps(_index.Apps, ShowsRecentlyAdded ? _index.RecentlyAdded : Array.Empty<AppEntry>());

            return _allAppsFlyout = flyout;
        }

        private void ToggleAllAppsFlyout()
        {
            if (IsAllAppsFlyoutOpen) CloseAllAppsFlyout();
            else                     OpenAllAppsFlyout();
        }

        /// <summary>
        /// Opens the panel against whichever side of the menu has room for it — the right by
        /// preference, the left when the menu sits at the right of the screen — matching the
        /// menu's height exactly, so the two read as one surface split in two.
        /// </summary>
        private void OpenAllAppsFlyout()
        {
            if (_hwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(_hwnd, out var menu)) return;

            ClosePowerTray();   // the two share the menu's side

            var centre  = new NativeMethods.POINT { X = (menu.Left + menu.Right) / 2, Y = (menu.Top + menu.Bottom) / 2 };
            var monitor = NativeMethods.MonitorFromPoint(centre, NativeMethods.MONITOR_DEFAULTTONEAREST);
            var info    = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            if (monitor == IntPtr.Zero || !NativeMethods.GetMonitorInfo(monitor, ref info)) return;

            double scale = MonitorScale(monitor);
            int    width = (int)Math.Round(AllAppsFlyoutWidthDip * scale);
            int    gap   = (int)Math.Round(AllAppsFlyoutGapDip   * scale);
            var    work  = info.rcWork;

            bool fitsRight = menu.Right + gap + width <= work.Right;
            bool fitsLeft  = menu.Left  - gap - width >= work.Left;
            bool onRight   = fitsRight || !fitsLeft;

            int x = onRight
                ? Math.Min(menu.Right + gap, work.Right - width)
                : menu.Left - gap - width;

            var flyout = EnsureAllAppsFlyout();
            flyout.ShowAt(new NativeMethods.RECT { Left = x, Top = menu.Top, Right = x + width, Bottom = menu.Bottom },
                          fromLeft: onRight);

            AllAppsChevron.Text = onRight ? "\uE76B" : "\uE76C";
            LogService.Debug($"All apps panel opened on the {(onRight ? "right" : "left")}.");
        }

        private void CloseAllAppsFlyout()
        {
            if (!IsAllAppsFlyoutOpen) return;

            _allAppsFlyout!.HidePanel();
            AllAppsChevron.Text = "\uE76C";
        }

        // ── Search ───────────────────────────────────────────────────────────

        /// <summary>
        /// Typed while the menu was still rising, and not yet acted on. Switching to the results
        /// and filling them in is a layout pass of the whole menu, and done mid-rise it was the
        /// longest frame of the opening; the text shows in the box at once and the results follow
        /// the moment the menu lands.
        /// </summary>
        private bool _searchHeldForRise;

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text)
                ? Visibility.Visible : Visibility.Collapsed;

            if (_state == State.Opening && _frameStep is not null && SearchBox.Text.Length > 0)
            {
                _searchHeldForRise = true;
                return;
            }

            _searchHeldForRise = false;
            ApplySearchText();
        }

        /// <summary>Acts on text held back during the rise, if there is any.</summary>
        private void FlushHeldSearch()
        {
            if (!_searchHeldForRise) return;

            _searchHeldForRise = false;
            ApplySearchText();
        }

        private void ApplySearchText()
        {
            var text  = SearchBox.Text;
            var query = SearchQuery.Parse(text);

            _searchDebounce.Stop();
            _searchCts?.Cancel();
            _searchGeneration++;

            // Only a box with nothing in it puts the search away. A scope on its own ("app:")
            // is still a search, waiting for its term, and keeps the chips on screen.
            if (string.IsNullOrWhiteSpace(text))
            {
                _searchResults.Clear();
                ShowView(_lastNonSearchView, animate: false);
                return;
            }

            // Typing means searching; the results take over and the panels step aside.
            CloseAllAppsFlyout();
            ClosePowerTray();

            ShowView(View.Search, animate: SearchView.Visibility != Visibility.Visible);
            ShowScope(query.Scope);

            if (query.IsEmpty)
            {
                _searchResults.Clear();
                _localResultCount = 0;
                SearchStatusText.Text = $"Type to search {SearchQuery.DisplayName(query.Scope).ToLowerInvariant()}";
                return;
            }

            // Apps and settings resolve instantly from memory, so results are on screen before the
            // keystroke is finished; the file index only ever appends to them.
            RenderLocalResults(query);

            if (query.Includes(SearchScope.Files) || query.Includes(SearchScope.Folders))
                _searchDebounce.Start();
            else if (_searchResults.Count == 0)
                SearchStatusText.Text = "No results";
        }

        /// <summary>
        /// How many of each kind a search shows: a few of everything when it is open, many more of
        /// the one kind it has been narrowed to.
        /// </summary>
        private static int ResultsOf(SearchQuery query, SearchScope kind, int mixed, int alone) =>
            !query.Includes(kind) ? 0 : query.Scope == kind ? alone : mixed;

        private void RenderLocalResults(SearchQuery query)
        {
            // Gathered first and handed over in one go: one change for the list to lay out, not one
            // per row.
            var results = new List<SearchResultItem>();

            // A sum or a conversion is answered first, on an open search only.
            if (query.Scope == SearchScope.All && QuickAnswer.For(query.Term) is { } answer)
            {
                results.Add(new SearchResultItem
                {
                    Name   = answer.Shown,
                    Target = answer.Value,
                    Kind   = SearchResultKind.Answer,
                });
            }

            int apps = ResultsOf(query, SearchScope.Apps, 6, 24);
            if (apps > 0)
            {
                foreach (var app in _index.Search(query.Term, apps, Settings.LaunchCounts))
                {
                    results.Add(new SearchResultItem
                    {
                        Name    = app.Name,
                        Target  = app.Id,
                        Kind    = SearchResultKind.App,
                        App     = app,
                        IconKey = app.Id,
                    });
                }
            }

            int settings = ResultsOf(query, SearchScope.Settings, 4, 16);
            if (settings > 0)
                foreach (var setting in SystemSettingsCatalog.Search(query.Term, settings))
                    results.Add(setting);

            // Files and folders by name, from memory; the Windows Search index only adds to these.
            if (_fileIndex.IsReady && (query.Includes(SearchScope.Files) || query.Includes(SearchScope.Folders)))
            {
                bool? folders = query.Scope switch
                {
                    SearchScope.Folders => true,
                    SearchScope.Files   => false,
                    _                   => null,
                };
                results.AddRange(_fileIndex.Search(query.Term, folders is null ? 5 : 30, folders));
            }

            _localResultCount = results.Count;
            MarkPinned(results);

            AppendWebResult(results, query);
            _searchResults.ReplaceAll(results);

            SearchStatusText.Text = query.Scope switch
            {
                SearchScope.All when _localResultCount > 0 => "Best match",
                SearchScope.All                            => "Searching…",
                SearchScope.Files or SearchScope.Folders   => "Searching…",
                var scope                                  => SearchQuery.DisplayName(scope),
            };

            if (_searchResults.Count > 0) SearchResultsList.SelectedIndex = 0;
        }

        /// <summary>
        /// The web row: offered on every open search when the setting is on, and always when the
        /// search has been narrowed to the web — asking for it by name is reason enough.
        /// </summary>
        private void AppendWebResult(List<SearchResultItem> results, SearchQuery query)
        {
            bool wanted = query.Scope == SearchScope.Web || (query.Scope == SearchScope.All && Settings.SearchWeb);
            if (!wanted || query.IsEmpty) return;

            results.Add(new SearchResultItem
            {
                Name   = $"Search {SearchEngines.DisplayName(Settings.SearchEngine)} " +
                         $"for “{query.Term}”",
                Target = query.Term,
                Kind   = SearchResultKind.Web,
            });
        }

        private async void SearchDebounce_Tick(object? sender, EventArgs e)
        {
            _searchDebounce.Stop();

            var text  = SearchBox.Text;
            var query = SearchQuery.Parse(text);
            if (query.IsEmpty) return;

            int generation = ++_searchGeneration;

            _searchCts?.Cancel();
            _searchCts = new CancellationTokenSource();

            bool? folders = query.Scope switch
            {
                SearchScope.Folders => true,
                SearchScope.Files   => false,
                _                   => null,
            };

            List<SearchResultItem> files;
            try
            {
                files = await _fileSearch.SearchAsync(query.Term, folders is null ? 12 : 30, _searchCts.Token, folders);
            }
            catch (OperationCanceledException) { return; }

            // Another keystroke landed while the index was working.
            if (generation != _searchGeneration || !string.Equals(text, SearchBox.Text, StringComparison.Ordinal))
                return;

            MergeFileResults(files, query);
        }

        // ── Search scope ─────────────────────────────────────────────────────

        private void ShowScope(SearchScope scope)
        {
            foreach (var chip in ScopeChips.Children.OfType<RadioButton>())
                chip.IsChecked = string.Equals(chip.Tag as string, scope.ToString(), StringComparison.Ordinal);
        }

        private void ScopeChip_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not RadioButton { Tag: string tag } || !Enum.TryParse(tag, out SearchScope scope)) return;
            SetScope(scope);
        }

        /// <summary>Rewrites the box with <paramref name="scope"/>'s prefix in front of the same term.</summary>
        private void SetScope(SearchScope scope)
        {
            var query = SearchQuery.Parse(SearchBox.Text);
            if (query.Scope == scope) { FocusSearchBox(); return; }

            // "All" on a box holding only a scope empties it, which puts the search away: with
            // nothing typed and nothing narrowed, there is nothing being searched for.
            SearchBox.Text = query.WithScope(scope);
            FocusSearchBox();
        }

        /// <summary>Tab and Shift+Tab step through the scopes while a search is up.</summary>
        private void CycleScope(int step)
        {
            var current = SearchQuery.Parse(SearchBox.Text).Scope;
            int at      = Array.IndexOf(SearchQuery.Order, current);
            int count   = SearchQuery.Order.Length;

            SetScope(SearchQuery.Order[((at + step) % count + count) % count]);
        }

        private void MergeFileResults(List<SearchResultItem> files, SearchQuery query)
        {
            int selected = SearchResultsList.SelectedIndex;

            // Drop the previous batch, keeping the instant local results untouched at the top.
            var results = _searchResults.Take(_localResultCount).ToList();

            var seen = new HashSet<string>(
                results.Select(r => r.Target), StringComparer.OrdinalIgnoreCase);

            foreach (var file in files)
            {
                if (!seen.Add(file.Target)) continue;
                results.Add(file);
            }

            MarkPinned(files);

            AppendWebResult(results, query);
            _searchResults.ReplaceAll(results);

            SearchStatusText.Text = _searchResults.Count switch
            {
                0 => "No results",
                _ when query.Scope != SearchScope.All => SearchQuery.DisplayName(query.Scope),
                _ => _localResultCount > 0 ? "Best match" : "Results",
            };

            SearchResultsList.SelectedIndex =
                selected >= 0 && selected < _searchResults.Count ? selected : (_searchResults.Count > 0 ? 0 : -1);
        }

        // ── Keyboard ─────────────────────────────────────────────────────────

        private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (HandleSearchKey(e.Key, Keyboard.Modifiers)) e.Handled = true;
        }

        /// <summary>The search box's own keys: true when <paramref name="key"/> was one of them.</summary>
        private bool HandleSearchKey(Key key, ModifierKeys modifiers)
        {
            // Enter or an arrow during the rise acts on results; have them first.
            FlushHeldSearch();

            switch (key)
            {
                case Key.Escape:
                    if (SearchBox.Text.Length > 0) SearchBox.Text = string.Empty;
                    else if (AppsLetterPicker.Visibility == Visibility.Visible) AppsLetterPicker.Visibility = Visibility.Collapsed;
                    else if (IsPowerTrayOpen)      ClosePowerTray();
                    else if (IsAllAppsFlyoutOpen)  CloseAllAppsFlyout();
                    else Dismiss(animated: true, reason: "escape");
                    return true;

                case Key.Enter:
                    ActivateSelected(ActiveList);
                    return true;

                case Key.Down:
                    MoveSelection(1);
                    return true;

                case Key.Up:
                    MoveSelection(-1);
                    return true;

                case Key.Tab when _view == View.Search:
                    CycleScope(modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
                    return true;

                case Key.P when _view == View.Search && modifiers == ModifierKeys.Control:
                    if (SearchResultsList.SelectedItem is SearchResultItem selected) ToggleSearchPin(selected);
                    return true;
            }

            return false;
        }

        // ── Typing without the foreground ────────────────────────────────────

        /// <summary>
        /// True while the menu is open but Windows will not give it the foreground — opened from
        /// the Start button, the shell's hidden search window (SearchHost) keeps it and refuses to
        /// let go. Typing would vanish into that window, so the keyboard hook catches it instead
        /// and hands it to <see cref="ApplyCapturedKey"/>.
        /// </summary>
        public event EventHandler<bool>? KeyboardCaptureChanged;

        private bool _capturingKeyboard;

        private void SetKeyboardCapture(bool capture)
        {
            if (_capturingKeyboard == capture) return;
            _capturingKeyboard = capture;

            LogService.Info(capture
                ? "Foreground withheld; typing is routed to the search box through the keyboard hook."
                : "Typing back on the normal route.");
            KeyboardCaptureChanged?.Invoke(this, capture);
        }

        /// <summary>A keystroke caught by the hook while the menu could not have the keyboard.</summary>
        public void ApplyCapturedKey(int vk, string? text, bool shift)
        {
            if (!IsMenuOpen || !_capturingKeyboard) return;

            var key = KeyInterop.KeyFromVirtualKey(vk);
            if (HandleSearchKey(key, shift ? ModifierKeys.Shift : ModifierKeys.None)) return;

            if (key == Key.Back)
            {
                if (SearchBox.SelectionLength > 0)
                    SearchBox.SelectedText = string.Empty;
                else if (SearchBox.CaretIndex > 0)
                {
                    int caret = SearchBox.CaretIndex;
                    SearchBox.Text       = SearchBox.Text.Remove(caret - 1, 1);
                    SearchBox.CaretIndex = caret - 1;
                }
                return;
            }

            if (!string.IsNullOrEmpty(text))
            {
                int caret = SearchBox.CaretIndex + text.Length;
                SearchBox.SelectedText = text;
                SearchBox.SelectionLength = 0;
                SearchBox.CaretIndex = caret;
            }
        }

        private void ResultList_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Enter:
                    ActivateSelected((ListBox)sender);
                    e.Handled = true;
                    break;

                case Key.Escape:
                    Dismiss(animated: true, reason: "escape");
                    e.Handled = true;
                    break;

                case Key.Up when ((ListBox)sender).SelectedIndex <= 0:
                    FocusSearchBox();
                    e.Handled = true;
                    break;
            }
        }

        private ListBox? ActiveList => _view switch
        {
            View.Search  => SearchResultsList,
            View.AllApps => AllAppsList,

            // The panel never has the keyboard itself; the menu's search box drives it.
            _ => IsAllAppsFlyoutOpen ? _allAppsFlyout!.List : null,
        };

        private void MoveSelection(int delta)
        {
            var list = ActiveList;
            if (list is null || list.Items.Count == 0) return;

            int next = Math.Clamp(list.SelectedIndex + delta, 0, list.Items.Count - 1);
            list.SelectedIndex = next;
            list.ScrollIntoView(list.Items[next]);
        }

        private void FocusSearchBox()
        {
            SearchBox.Focus();
            SearchBox.CaretIndex = SearchBox.Text.Length;
        }

        // ── Activation ───────────────────────────────────────────────────────

        private void ActivateSelected(ListBox? list)
        {
            var item = list?.SelectedItem ?? _searchResults.FirstOrDefault();
            if (item is not null) Launch(item);
        }

        private void ResultList_Click(object sender, MouseButtonEventArgs e)
        {
            // A button on the row (pin) does its own thing; the row launching too would close the menu.
            if (FindAncestor<ButtonBase>(e.OriginalSource as DependencyObject) is not null) return;

            // Windows 11 launches on a single click; walk up to the row that was hit.
            var container = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
            if (container?.DataContext is null) return;

            Launch(container.DataContext);
            e.Handled = true;
        }

        private void Launch(object item)
        {
            switch (item)
            {
                case AppEntry app:
                    _launcher.Launch(app);
                    break;

                case SearchResultItem { Kind: SearchResultKind.App, App: { } app }:
                    _launcher.Launch(app);
                    break;

                case SearchResultItem { Kind: SearchResultKind.Web } web:
                    _launcher.OpenWebSearch(web.Target);
                    break;

                case SearchResultItem { Kind: SearchResultKind.Answer } answer:
                    try   { Clipboard.SetText(answer.Target); }
                    catch (Exception ex) { LogService.Warn($"Could not copy the answer: {ex.Message}"); }
                    break;

                case SearchResultItem result:
                    _launcher.LaunchPath(result.Target);
                    break;

                case PinnedLink link:
                    _launcher.LaunchPath(link.Target);
                    break;

                case RecentFileEntry { App: { } app }:
                    _launcher.Launch(app);
                    break;

                case RecentFileEntry recent:
                    _launcher.LaunchPath(recent.TargetPath);
                    break;

                default:
                    return;
            }

            Dismiss(animated: true, reason: "launch");
        }

        private void RecentFile_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: RecentFileEntry entry }) Launch(entry);
        }

        // ── Context menus ────────────────────────────────────────────────────

        private void AppList_RightClick(object sender, MouseButtonEventArgs e)
        {
            var container = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
            if (container is null) return;

            container.IsSelected = true;

            AppEntry? app = container.DataContext switch
            {
                AppEntry entry                                       => entry,
                SearchResultItem { App: { } entry }                  => entry,
                _                                                    => null,
            };

            string? path = container.DataContext switch
            {
                AppEntry entry          => entry.FilePath,
                SearchResultItem result => result.Kind is SearchResultKind.File or SearchResultKind.Folder
                                            ? result.Target : null,
                _                       => null,
            };

            PinnedLink? link = container.DataContext is SearchResultItem item ? LinkFor(item) : null;

            if (app is null && path is null && link is null) return;

            ShowMenuAt(BuildContextMenu(app, pinned: false, container, path, link), container);
            e.Handled = true;
        }

        /// <summary>What a result that is not an app would be pinned as; null for apps and web searches.</summary>
        private static PinnedLink? LinkFor(SearchResultItem result) => result.Kind switch
        {
            SearchResultKind.File or SearchResultKind.Folder => PinnedLink.ForPath(result.Target, result.Name),
            SearchResultKind.Setting => new PinnedLink { Name = result.Name, Target = result.Target, Kind = PinKind.Setting },
            _ => null,
        };

        // ── Pinning from search ──────────────────────────────────────────────

        /// <summary>The grid tile a search result is pinned as, or null when it is not pinned.</summary>
        private Button? PinnedTileFor(SearchResultItem result) => result switch
        {
            { Kind: SearchResultKind.App, App: { } app } => PinnedTileFor(app),
            _ when LinkFor(result) is { } link             => PinnedTileFor(link),
            _                                              => null,
        };

        /// <summary>Brings each row's pin button up to date with the grid.</summary>
        private void MarkPinned(IEnumerable<SearchResultItem> results)
        {
            foreach (var result in results)
                if (result.CanPin) result.IsPinned = PinnedTileFor(result) is not null;
        }

        private void SearchPin_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: SearchResultItem result }) ToggleSearchPin(result);
            FocusSearchBox();
            e.Handled = true;
        }

        /// <summary>
        /// Pins the result, or unpins it if it is pinned already. The search stays up either way:
        /// pinning a few things from one search should not mean typing it again for each.
        /// </summary>
        private void ToggleSearchPin(SearchResultItem result)
        {
            if (!result.CanPin) return;

            if (PinnedTileFor(result) is { } tile)
                UnpinTile(tile, only: result.App);
            else if (result.App is { } app)
                PinApp(app, showGrid: false);
            else if (LinkFor(result) is { } link)
                PinLink(link, showGrid: false);

            result.IsPinned = PinnedTileFor(result) is not null;
        }

        private static void ShowMenuAt(ContextMenu menu, FrameworkElement owner)
        {
            menu.PlacementTarget = owner;
            menu.Placement       = PlacementMode.MousePoint;
            menu.IsOpen          = true;
        }

        /// <param name="pinned">True for a tile on the grid, whose menu unpins and resizes that tile.</param>
        /// <param name="link">For something that is not an app, what pinning it would pin.</param>
        private ContextMenu BuildContextMenu(AppEntry? app, bool pinned, FrameworkElement owner,
                                             string? filePath = null, PinnedLink? link = null)
        {
            var menu = new ContextMenu();
            var path = filePath ?? app?.FilePath;

            if (app is not null) AddJumpList(menu, app);

            menu.Items.Add(MenuItemFor("Open", () =>
            {
                if (app is not null)       Launch(app);
                else if (link is not null) Launch(link);
                else if (path is not null) { _launcher.LaunchPath(path); Dismiss(animated: true); }
            }, Glyph.Open));

            if (path is not null && File.Exists(path))
            {
                menu.Items.Add(MenuItemFor("Run as administrator", () =>
                {
                    RunElevated(path);
                    Dismiss(animated: true);
                }, Glyph.Admin));
            }

            menu.Items.Add(new Separator());

            if (pinned)
            {
                menu.Items.Add(MenuItemFor("Unpin from Start", () => UnpinTile((Button)owner), Glyph.Unpin));
                menu.Items.Add(SizeMenu((Button)owner));
            }
            else if (app is not null || link is not null)
            {
                // Somewhere other than the grid — a search result, All apps — it says what is true:
                // pinned already, or not yet.
                Button? tile = app is not null ? PinnedTileFor(app) : PinnedTileFor(link!);

                menu.Items.Add(tile is not null
                    ? MenuItemFor("Unpin from Start", () => UnpinTile(tile, only: app), Glyph.Unpin)
                    : MenuItemFor("Pin to Start", () =>
                      {
                          if (app is not null) PinApp(app);
                          else                 PinLink(link!);
                      }, Glyph.Pin));
            }

            if (path is not null)
                menu.Items.Add(MenuItemFor("Open file location", () => _launcher.OpenFileLocation(path), Glyph.Folder));

            if (app is { IsShellApp: true }) AddUninstall(menu, app);

            GuardDeactivation(menu);
            return menu;
        }

        private const int JumpListLength = 8;

        /// <summary>
        /// The files the app opened lately, as on its taskbar jump list, above the rest of the
        /// menu under a heading of their own. Nothing at all for an app Windows keeps no list for.
        /// <para>
        /// Read on the shell thread and added once ready, rather than before the menu opens: it is
        /// COM calls and a file check per entry, and one entry on a sleeping share held the whole
        /// UI for as long as that share took to answer. Normally it lands before the menu has
        /// finished fading in.
        /// </para>
        /// </summary>
        private void AddJumpList(ContextMenu menu, AppEntry app)
        {
            string id = app.Id;

            ShellWorker.Run(() => (Recent: JumpLists.For(id, JumpListLength), Tasks: JumpLists.Tasks(id, JumpListLength)))
                .ContinueWith(t =>
                {
                    if (!t.IsCompletedSuccessfully) return;

                    var (recent, tasks) = t.Result;
                    if (recent.Count == 0 && tasks.Count == 0) return;

                    int at = 0;
                    at = InsertJumpListSection(menu, at, "Recent", recent);
                    at = InsertJumpListSection(menu, at, "Tasks", tasks);
                    menu.Items.Insert(at, new Separator());
                }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        /// <returns>The index after the last item inserted.</returns>
        private int InsertJumpListSection(ContextMenu menu, int at, string heading, List<JumpLists.Item> entries)
        {
            if (entries.Count == 0) return at;

            menu.Items.Insert(at++, new MenuItem
            {
                Header     = heading,
                IsEnabled  = false,
                FontWeight = FontWeights.SemiBold,
            });

            foreach (var entry in entries)
            {
                var item = MenuItemFor(entry.Name, () =>
                {
                    OpenJumpListItem(entry);
                    Dismiss(animated: true, reason: "launch");
                }, entry.IsFolder ? Glyph.Folder : Glyph.File);
                item.ToolTip = entry.Arguments.Length > 0 ? $"{entry.Path} {entry.Arguments}" : entry.Path;
                menu.Items.Insert(at++, item);
            }

            return at;
        }

        private void OpenJumpListItem(JumpLists.Item entry)
        {
            if (entry.Arguments.Length == 0)
            {
                _launcher.LaunchPath(entry.Path);
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo(entry.Path, entry.Arguments)
                {
                    UseShellExecute  = true,
                    WorkingDirectory = entry.WorkingDirectory,
                });
            }
            catch (Exception ex)
            {
                LogService.Warn($"Could not open jump list item {entry.Name}: {ex.Message}");
            }
        }

        /// <summary>The menu for a pinned file, folder, website or Settings page.</summary>
        private ContextMenu BuildLinkMenu(PinnedLink link, Button tile)
        {
            var menu = new ContextMenu();

            menu.Items.Add(MenuItemFor("Open", () => Launch(link), Glyph.Open));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItemFor("Unpin from Start", () => UnpinTile(tile), Glyph.Unpin));
            menu.Items.Add(SizeMenu(tile));

            if (link.Kind == PinKind.Directory)
                menu.Items.Add(MenuItemFor("Show contents in Start", () => SwapTile(tile, BuildLiveFolderTile(NewLiveFolder(link.Target, link.Name))), Glyph.Folder));

            if (link.IsPath)
                menu.Items.Add(MenuItemFor("Open file location", () => _launcher.OpenFileLocation(link.Target), Glyph.Folder));

            GuardDeactivation(menu);
            return menu;
        }

        /// <summary>Small, Wide and Large, with a tick against the size the tile is now.</summary>
        private MenuItem SizeMenu(Button tile)
        {
            var size    = new MenuItem { Header = "Size" };
            var current = TileGrid.GetSpan(tile);

            size.Icon = new TextBlock
            {
                Style    = (Style)FindResource("GlyphStyle"),
                Text     = Glyph.Resize,
                FontSize = 14,
            };

            foreach (var (span, label) in new[] { (TileSpan.Small, "Small"), (TileSpan.Wide, "Wide"), (TileSpan.Large, "Large") })
            {
                var option = MenuItemFor(label, () => ResizeTile(tile, span));
                option.IsChecked = span == current;
                size.Items.Add(option);
            }

            return size;
        }

        /// <summary>
        /// Swaps the tile for one of the new size in the same slot, gliding the tiles around it to
        /// where the new size puts them.
        /// </summary>
        private void ResizeTile(Button tile, TileSpan span)
        {
            if (TileGrid.GetSpan(tile) == span) return;

            var panel = PanelOf(tile);
            if (panel is null || BuildTileFor(tile.Tag, span) is not { } resized) return;

            Glide(RootBorder, resized, new Panel[] { panel.Wrap }, () =>
            {
                int at = panel.Wrap.Children.IndexOf(tile);
                panel.Wrap.Children.RemoveAt(at);
                panel.Wrap.Children.Insert(at, resized);
            });

            SaveGroups();
        }

        /// <summary>
        /// Adds Uninstall, hidden until the shell says the app has one. The shell is asked rather
        /// than told: it already knows which apps Windows will not remove — Settings, Edge, most
        /// of the inbox apps — and offers the verb on exactly the rest. The question goes to the
        /// shell thread, so the menu opens at once and the item turns up a moment later.
        /// </summary>
        private void AddUninstall(ContextMenu menu, AppEntry app)
        {
            var separator = new Separator { Visibility = Visibility.Collapsed };
            var item      = MenuItemFor("Uninstall", () => Uninstall(app), Glyph.Uninstall);
            item.Visibility = Visibility.Collapsed;

            menu.Items.Add(separator);
            menu.Items.Add(item);

            string parsingName = $@"{Shell.AppsFolder}\{app.Id}";

            ShellWorker.Run(() => Shell.HasVerb(parsingName, UninstallVerb)).ContinueWith(t =>
            {
                if (!t.IsCompletedSuccessfully || !t.Result) return;
                separator.Visibility = Visibility.Visible;
                item.Visibility      = Visibility.Visible;
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private const string UninstallVerb = "Uninstall";

        /// <summary>
        /// Hands the app to the shell's own Uninstall, which is what Explorer's menu runs: a desktop
        /// app opens its entry in Installed apps, where its own uninstaller takes over; a packaged
        /// app is removed outright. That second one is asked about here first, since nothing after
        /// this point gives the user a chance to change their mind.
        /// </summary>
        private void Uninstall(AppEntry app)
        {
            bool packaged = app.Id.Contains('!') && !app.Id.Contains('\\');

            if (packaged)
            {
                _deactivateGuard++;
                MessageBoxResult answer;
                try
                {
                    answer = MessageBox.Show(this,
                        $"{app.Name} and its related info will be uninstalled.",
                        "Uninstall", MessageBoxButton.OKCancel, MessageBoxImage.None, MessageBoxResult.Cancel);
                }
                finally { ReleaseDeactivationGuard(dismissIfFocusLost: false); }

                if (answer != MessageBoxResult.OK) return;
            }

            Dismiss(animated: true, reason: "uninstall");

            string parsingName = $@"{Shell.AppsFolder}\{app.Id}";
            LogService.Info($"Uninstalling {app.Name} ({app.Id}).");

            ShellWorker.Run(() => Shell.InvokeVerb(parsingName, UninstallVerb, IntPtr.Zero)).ContinueWith(t =>
            {
                if (!t.IsCompletedSuccessfully || !t.Result)
                {
                    LogService.Warn($"The shell's Uninstall did not run for {app.Id}.");
                    return;
                }

                // A packaged app leaves nothing in the Start Menu folders for the watcher to see go,
                // so its tile would stay until the next rebuild. Removal takes a few seconds.
                if (packaged)
                    _ = Task.Delay(TimeSpan.FromSeconds(8)).ContinueWith(_ => _index.RefreshAsync());
            }, TaskScheduler.Default);
        }

        /// <summary>Segoe Fluent glyphs for the context menus.</summary>
        private static class Glyph
        {
            public const string Open   = "\uE8A7";
            public const string Folder = "\uE838";
            public const string Admin  = "\uEA18";
            public const string Pin    = "\uE718";
            public const string Unpin  = "\uE77A";
            public const string Rename = "\uE8AC";
            public const string Uninstall = "\uE74D";
            public const string Resize    = "\uE740";
            public const string File      = "\uE8A5";
        }

        private MenuItem MenuItemFor(string header, Action action, string? glyph = null)
        {
            var item = new MenuItem { Header = header };

            if (glyph is not null)
            {
                item.Icon = new TextBlock
                {
                    Style    = (Style)FindResource("GlyphStyle"),
                    Text     = glyph,
                    FontSize = 14,
                };
            }

            item.Click += (_, _) => action();
            return item;
        }

        private void RunElevated(string path)
        {
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "runas" });
            }
            catch { /* the user cancelled the elevation prompt */ }
        }

        private static bool TileHolds(Button tile, AppEntry app) => tile.Tag switch
        {
            AppEntry pinned => ReferenceEquals(pinned, app) ||
                               string.Equals(pinned.Id, app.Id, StringComparison.OrdinalIgnoreCase),
            AppFolder folder => folder.Apps.Any(
                                   a => string.Equals(a.Id, app.Id, StringComparison.OrdinalIgnoreCase)),
            _ => false,
        };

        /// <summary>
        /// The grid tile that pins <paramref name="app"/>: its own tile, or the folder holding it.
        /// Null when it is not pinned.
        /// </summary>
        private Button? PinnedTileFor(AppEntry app)
        {
            EnsurePinnedBuilt();
            return _groupPanels.SelectMany(p => p.Wrap.Children.OfType<Button>()).FirstOrDefault(t => TileHolds(t, app));
        }

        private Button? PinnedTileFor(PinnedLink link)
        {
            EnsurePinnedBuilt();
            return _groupPanels.SelectMany(p => p.Wrap.Children.OfType<Button>())
                               .FirstOrDefault(t => t.Tag is PinnedLink pinned && pinned.Matches(link));
        }

        /// <summary>
        /// Unpins one tile. A folder found by looking for one of its apps gives up only that app:
        /// unpinning an app from search must not take the rest of its folder with it.
        /// </summary>
        private void UnpinTile(Button tile, AppEntry? only = null)
        {
            if (only is not null && tile.Tag is AppFolder folder)
            {
                var member = folder.Apps.FirstOrDefault(a => string.Equals(a.Id, only.Id, StringComparison.OrdinalIgnoreCase));
                if (member is not null) RemoveFromFolder(tile, folder, member, unpin: true);
                return;
            }

            var panel = PanelOf(tile);
            if (panel is null) return;

            panel.Wrap.Children.Remove(tile);
            UpdateEmptyState(panel);
            SaveGroups();
        }

        private void PinLink(PinnedLink link, bool showGrid = true)
        {
            EnsurePinnedBuilt();
            if (_groupPanels.Count == 0 || PinnedTileFor(link) is not null) return;

            _groupPanels[0].Wrap.Children.Add(BuildLinkTile(link));
            UpdateEmptyStates();
            SaveGroups();

            if (showGrid && !IsCompact) ShowView(View.Pinned, animate: true);
        }

        private void PinApp(AppEntry app, bool showGrid = true)
        {
            EnsurePinnedBuilt();
            if (_groupPanels.Count == 0) return;

            if (_groupPanels.Any(p => p.Wrap.Children.OfType<Button>().Any(t => TileHolds(t, app)))) return;

            _groupPanels[0].Wrap.Children.Add(BuildAppTile(app));
            UpdateEmptyStates();
            SaveGroups();

            // Compact stays where it is: the grid is one click away, and jumping there would
            // yank the menu down from under the pointer.
            if (showGrid && !IsCompact) ShowView(View.Pinned, animate: true);
        }

        // ── Footer ───────────────────────────────────────────────────────────

        /// <summary>
        /// The signed-in user's display name and account picture, as the shell's own Start shows
        /// them. The login name and an initial go up at once; the rest is looked up off the UI
        /// thread, since the display name can mean a round trip to a domain controller.
        /// </summary>
        private void PopulateUserTile()
        {
            ShowUserName(Environment.UserName);

            Task.Run(() => (Name: UserAccount.DisplayName(), Picture: UserAccount.PicturePath()))
                .ContinueWith(t =>
                {
                    if (!t.IsCompletedSuccessfully) return;

                    if (!string.IsNullOrWhiteSpace(t.Result.Name)) ShowUserName(t.Result.Name!);
                    if (t.Result.Picture is { } picture) ShowUserPicture(picture);
                }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private void ShowUserName(string name)
        {
            UserName.Text    = string.IsNullOrWhiteSpace(name) ? "User" : name;
            UserInitial.Text = char.ToUpperInvariant(UserName.Text[0]).ToString();
        }

        private void ShowUserPicture(string path)
        {
            try
            {
                var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                bitmap.BeginInit();
                bitmap.UriSource         = new Uri(path);
                bitmap.DecodePixelWidth  = 64;
                bitmap.CacheOption       = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bitmap.EndInit();
                bitmap.Freeze();

                UserPicture.Fill       = new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill };
                UserPicture.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                LogService.Debug($"Account picture not shown: {ex.Message}");
            }
        }

        private void UserTile_Click(object sender, RoutedEventArgs e)
        {
            _launcher.OpenUrl("ms-settings:yourinfo");
            Dismiss(animated: true);
        }

        private void WindowsStart_Click(object sender, RoutedEventArgs e) =>
            ((App)Application.Current).ShowWindowsStart();

        /// <summary>
        /// Puts the footer's places back to what Settings asks for, between the Windows Start
        /// button and Power, in the catalog's order.
        /// </summary>
        private void RebuildFooterPlaces()
        {
            foreach (var old in FooterIcons.Children.OfType<Button>().Where(b => b.Tag is FooterPlace or CustomFooterButton).ToList())
                FooterIcons.Children.Remove(old);

            _toggleRefreshers.Clear();

            int at = FooterIcons.Children.IndexOf(PowerCell);

            foreach (var key in Settings.FooterButtons)
            {
                Button? button =
                    FooterPlace.Find(key) is { } place ? (place.IsToggle ? BuildToggleButton(place) : BuildPlaceButton(place)) :
                    Settings.CustomFooterButtons.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase))
                        is { } custom ? BuildCustomFooterButton(custom) : null;

                if (button is null) continue;

                AttachFooterDrag(button);
                FooterIcons.Children.Insert(at++, button);
            }
        }

        private Button BuildPlaceButton(FooterPlace place)
        {
            var button = new Button
            {
                Style   = (Style)FindResource("IconButtonStyle"),
                ToolTip = place.Label,
                Tag     = place,
                Content = new TextBlock
                {
                    Style    = (Style)FindResource("GlyphStyle"),
                    Text     = place.Glyph,
                    FontSize = 16,
                },
            };
            System.Windows.Automation.AutomationProperties.SetName(button, place.Label);
            button.Click += (_, _) => OpenFooterPlace(place);
            return button;
        }

        /// <summary>
        /// One of the user's own buttons. Shows the target's own icon when it is something on
        /// disk, a globe for a web address, and a link otherwise.
        /// </summary>
        private Button BuildCustomFooterButton(CustomFooterButton custom)
        {
            string expanded = Environment.ExpandEnvironmentVariables(custom.Target.Trim());
            string label    = custom.DisplayName;
            bool   web      = expanded.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                              expanded.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

            var glyph = new TextBlock
            {
                Style    = (Style)FindResource("GlyphStyle"),
                Text     = web ? "\uE774" : "\uE71B",
                FontSize = 16,
            };

            var content = new Grid { Width = 18, Height = 18 };
            content.Children.Add(glyph);

            var button = new Button
            {
                Style   = (Style)FindResource("IconButtonStyle"),
                ToolTip = label,
                Tag     = custom,
                Content = content,
            };
            System.Windows.Automation.AutomationProperties.SetName(button, label);

            // Something on disk brings its own icon; it replaces the glyph once it has loaded.
            if (!web && (File.Exists(expanded) || Directory.Exists(expanded)))
            {
                IconService.Request(expanded, icon =>
                {
                    if (icon is null) return;

                    var image = new Image { Source = icon, Width = 18, Height = 18 };
                    RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                    content.Children.Clear();
                    content.Children.Add(image);
                });
            }

            button.Click += (_, _) =>
            {
                LogService.Info($"Custom footer button '{label}': opening {expanded}.");
                _launcher.LaunchPath(expanded);
                Dismiss(animated: true);
            };

            return button;
        }

        /// <summary>
        /// Shell folders such as the Recycle Bin have no path to open: they are virtual, assembled
        /// by the shell, and reached by the moniker that names them. Explorer is asked first
        /// because it is the one thing certain to know what that moniker means; handing it to the
        /// shell directly is the fallback, and reports if it fails the way every other launch from
        /// this menu does.
        /// </summary>
        private void OpenFooterPlace(FooterPlace place)
        {
            if (place.Key == "QuickSettings")
            {
                OpenQuickSettings();
                return;
            }

            if (place.Key == "Terminal")
            {
                OpenTerminal(elevated: false);
            }
            else if (place.IsShellFolder)
            {
                if (!TryStart(SystemPaths.Resolve("explorer.exe"), place.Target)) _launcher.OpenUrl(place.Target);
            }
            else
            {
                _launcher.OpenUrl(place.Target);
            }

            Dismiss(animated: true);
        }

        private static bool TryStart(string target)
        {
            try
            {
                Process.Start(new ProcessStartInfo(SystemPaths.Resolve(target)) { UseShellExecute = true });
                return true;
            }
            catch { return false; }
        }

        private static bool TryStart(string target, string arguments)
        {
            try
            {
                Process.Start(new ProcessStartInfo(target, arguments) { UseShellExecute = true });
                return true;
            }
            catch { return false; }
        }

        // ── Power tray ──────────────────────────────────────────────────────

        private const double PowerTrayWidthDip = 220;

        private PowerTray? _powerTray;

        private bool IsPowerTrayOpen => _powerTray?.IsShown == true;

        private void PowerButton_Click(object sender, RoutedEventArgs e)
        {
            if (IsPowerTrayOpen) ClosePowerTray();
            else                 OpenPowerTray();
        }

        private PowerTray EnsurePowerTray()
        {
            if (_powerTray is not null) return _powerTray;

            var tray = new PowerTray { Owner = this };

            tray.ActionInvoked += (_, action) =>
            {
                var none = new RoutedEventArgs();
                switch (action)
                {
                    case PowerAction.Lock:     Lock_Click(tray, none);     break;
                    case PowerAction.SignOut:  SignOut_Click(tray, none);  break;
                    case PowerAction.Sleep:    Sleep_Click(tray, none);    break;
                    case PowerAction.Restart:  Restart_Click(tray, none);  break;
                    case PowerAction.ShutDown: Shutdown_Click(tray, none); break;
                }
            };

            tray.ApplyComposition(_theme.IsDark, _shapeCorners ? BackdropMode.Solid : Settings.Backdrop, _theme.WindowBorderColorRef);
            return _powerTray = tray;
        }

        /// <summary>
        /// Pulls the tray out of whichever side of the menu has room — the right by preference —
        /// level with the menu top and bottom, as the All apps panel opens.
        /// </summary>
        private void OpenPowerTray()
        {
            if (_hwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(_hwnd, out var menu)) return;

            CloseAllAppsFlyout();   // the two share the menu's side

            var centre  = new NativeMethods.POINT { X = (menu.Left + menu.Right) / 2, Y = (menu.Top + menu.Bottom) / 2 };
            var monitor = NativeMethods.MonitorFromPoint(centre, NativeMethods.MONITOR_DEFAULTTONEAREST);
            var info    = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            if (monitor == IntPtr.Zero || !NativeMethods.GetMonitorInfo(monitor, ref info)) return;

            double scale = MonitorScale(monitor);
            int    width = (int)Math.Round(PowerTrayWidthDip   * scale);
            int    gap   = (int)Math.Round(AllAppsFlyoutGapDip * scale);
            var    work  = info.rcWork;

            bool fitsRight = menu.Right + gap + width <= work.Right;
            bool fitsLeft  = menu.Left  - gap - width >= work.Left;
            bool onRight   = fitsRight || !fitsLeft;

            int x = onRight
                ? Math.Min(menu.Right + gap, work.Right - width)
                : menu.Left - gap - width;

            EnsurePowerTray().ShowAt(
                new NativeMethods.RECT { Left = x, Top = menu.Top, Right = x + width, Bottom = menu.Bottom },
                fromLeft: onRight);
        }

        private void ClosePowerTray()
        {
            if (IsPowerTrayOpen) _powerTray!.HidePanel();
        }

        private static bool IsWithin(object source, DependencyObject ancestor)
        {
            for (var node = source as DependencyObject; node is not null;
                 node = node is Visual or System.Windows.Media.Media3D.Visual3D
                     ? VisualTreeHelper.GetParent(node)
                     : LogicalTreeHelper.GetParent(node))
            {
                if (ReferenceEquals(node, ancestor)) return true;
            }

            return false;
        }

        private void Lock_Click(object sender, RoutedEventArgs e)
        {
            ClosePowerTray();
            Dismiss(animated: false, reason: "power action");
            NativeMethods.LockWorkStation();
        }

        private void SignOut_Click(object sender, RoutedEventArgs e)
        {
            ClosePowerTray();
            Dismiss(animated: false, reason: "power action");
            NativeMethods.AcquireShutdownPrivilege();
            NativeMethods.ExitWindowsEx(NativeMethods.EWX_LOGOFF, NativeMethods.SHTDN_REASON_MAJOR_OTHER);
        }

        private void Sleep_Click(object sender, RoutedEventArgs e)
        {
            ClosePowerTray();
            Dismiss(animated: false, reason: "power action");
            NativeMethods.SetSuspendState(false, false, false);
        }

        private void Restart_Click(object sender, RoutedEventArgs e)
        {
            ClosePowerTray();
            Dismiss(animated: false, reason: "power action");
            NativeMethods.AcquireShutdownPrivilege();
            NativeMethods.ExitWindowsEx(
                NativeMethods.EWX_REBOOT,
                NativeMethods.SHTDN_REASON_MAJOR_OTHER | NativeMethods.SHTDN_REASON_FLAG_PLANNED);
        }

        /// <summary>
        /// Shuts down the way Windows' own Shut down does: powering off rather than stopping at
        /// "safe to turn off", and through Fast Startup when that is switched on — skipping it made
        /// every boot after a shutdown from this menu a full cold boot.
        /// </summary>
        private void Shutdown_Click(object sender, RoutedEventArgs e)
        {
            ClosePowerTray();
            Dismiss(animated: false, reason: "power action");
            NativeMethods.AcquireShutdownPrivilege();

            const uint Reason = NativeMethods.SHTDN_REASON_MAJOR_OTHER | NativeMethods.SHTDN_REASON_FLAG_PLANNED;
            uint flags = NativeMethods.EWX_SHUTDOWN | NativeMethods.EWX_POWEROFF;

            if (FastStartupEnabled() &&
                NativeMethods.ExitWindowsEx(flags | NativeMethods.EWX_HYBRID_SHUTDOWN, Reason))
                return;

            NativeMethods.ExitWindowsEx(flags, Reason);
        }

        private static bool FastStartupEnabled()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Control\Session Manager\Power");
                return key?.GetValue("HiberbootEnabled") is int enabled && enabled != 0;
            }
            catch { return false; }
        }

        // ── Helpers ──────────────────────────────────────────────────────────

        private static T? FindAncestor<T>(DependencyObject? start) where T : DependencyObject
        {
            while (start is not null)
            {
                if (start is T match) return match;

                start = start is Visual
                    ? VisualTreeHelper.GetParent(start)
                    : LogicalTreeHelper.GetParent(start);
            }

            return null;
        }
    }
}
