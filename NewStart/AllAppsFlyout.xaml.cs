using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using NewStart.Effects;
using NewStart.Interop;
using NewStart.Models;

namespace NewStart
{
    /// <summary>
    /// "All apps" as a panel that slides out beside the menu, instead of a page that replaces the
    /// pinned grid.
    /// <para>
    /// It never takes activation. The menu dismisses itself when it loses the foreground, and a
    /// side panel that took it on every click would either close the menu under the pointer or
    /// need the menu to second-guess every deactivation. With WS_EX_NOACTIVATE the menu stays the
    /// active window throughout: its search box keeps the keyboard, arrow keys and Enter are routed
    /// here by the menu, and clicks here still land because a click does not need activation.
    /// </para>
    /// </summary>
    public partial class AllAppsFlyout : Window
    {
        private const string Letters = "#ABCDEFGHIJKLMNOPQRSTUVWXYZ";

        private const double SlideFromX = -18;
        private const double SlideMs    = 170;

        private readonly MotionBlur _blur;
        private EventHandler?       _blurTracker;

        private IntPtr _hwnd;
        private IReadOnlyList<AppEntry> _apps   = Array.Empty<AppEntry>();
        private IReadOnlyList<AppEntry> _recent = Array.Empty<AppEntry>();
        private bool _appsBound;

        /// <summary>An app was clicked.</summary>
        public event EventHandler<AppEntry>? AppInvoked;

        /// <summary>An app was right-clicked; the menu builds the context menu, as it does for every list.</summary>
        public event EventHandler<AppContextRequest>? ContextRequested;

        /// <summary>The panel's own close button.</summary>
        public event EventHandler? CloseRequested;

        public AllAppsFlyout()
        {
            InitializeComponent();

            _blur = new MotionBlur(PanelContent);
            BuildLetterPicker();
        }

        public bool IsShown { get; private set; }

        /// <summary>The list the menu's keyboard handling drives while the panel is up.</summary>
        public ListBox List => AppsList;

        // ── Window plumbing ──────────────────────────────────────────────────

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);

            _hwnd = new WindowInteropHelper(this).Handle;

            HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);

            EnsureWindowStyles();
            Cloak(true);
        }

        public IntPtr Handle => _hwnd;

        /// <summary>
        /// As for the menu: a real frame so DWM composites a backdrop, minus its caption buttons,
        /// with WS_THICKFRAME kept for the full corner radius. Never activated, and out of Alt+Tab.
        /// Re-applied on every showing, because WPF rewrites these bits from its own view of the
        /// window — the reason a click in the panel once took the foreground and closed the menu.
        /// </summary>
        private void EnsureWindowStyles()
        {
            if (_hwnd == IntPtr.Zero) return;

            int style = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_STYLE);
            int ex    = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);

            int wantStyle = (style & ~(NativeMethods.WS_SYSMENU | NativeMethods.WS_MINIMIZEBOX | NativeMethods.WS_MAXIMIZEBOX))
                          | NativeMethods.WS_THICKFRAME;
            int wantEx = (ex | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE)
                       & ~NativeMethods.WS_EX_APPWINDOW;

            if (style == wantStyle && ex == wantEx) return;

            NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_STYLE,   wantStyle);
            NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, wantEx);
            NativeMethods.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER |
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);
        }

        private const int WM_MOUSEACTIVATE = 0x0021;
        private const int MA_NOACTIVATE    = 3;

        /// <summary>
        /// Refuses activation on a click outright, whatever the window styles say at the moment:
        /// the click is still delivered, but the menu keeps the foreground.
        /// </summary>
        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WM_MOUSEACTIVATE) return IntPtr.Zero;

            handled = true;
            return new IntPtr(MA_NOACTIVATE);
        }

        /// <summary>
        /// Matches the menu's backdrop. Always DWM's own rounding: unlike the menu, the panel has
        /// no differing top and bottom radii that would need a hand-cut region.
        /// </summary>
        public void ApplyComposition(bool dark, BackdropMode backdrop, uint borderColor)
        {
            if (_hwnd == IntPtr.Zero) new WindowInteropHelper(this).EnsureHandle();
            if (_hwnd == IntPtr.Zero) return;

            int isDark = dark ? 1 : 0;
            NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref isDark, sizeof(int));

            NativeMethods.DwmSetWindowAttributeU(_hwnd, NativeMethods.DWMWA_BORDER_COLOR, ref borderColor, sizeof(uint));

            int type = backdrop switch
            {
                BackdropMode.Mica  => NativeMethods.DWMSBT_MAINWINDOW,
                BackdropMode.Solid => NativeMethods.DWMSBT_NONE,
                _                  => NativeMethods.DWMSBT_TRANSIENTWINDOW,
            };
            NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE, ref type, sizeof(int));

            int corner = NativeMethods.DWMWCP_ROUND;
            NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

            if (HwndSource.FromHwnd(_hwnd)?.CompositionTarget is { } target)
                target.BackgroundColor = Colors.Transparent;
        }

        private void Cloak(bool cloaked)
        {
            if (_hwnd == IntPtr.Zero) return;

            int value = cloaked ? 1 : 0;
            NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DWMWA_CLOAK, ref value, sizeof(int));
        }

        // ── Contents ─────────────────────────────────────────────────────────

        /// <summary>
        /// Takes a new index. Bound to the list only while the panel is on screen: a ScrollViewer
        /// laid out in a hidden window settles on an empty viewport and never paints, the same
        /// trap the menu's pinned grid avoids.
        /// </summary>
        /// <param name="recentlyAdded">Listed again on top under their own heading; empty for none.</param>
        public void SetApps(IReadOnlyList<AppEntry> apps, IReadOnlyList<AppEntry> recentlyAdded)
        {
            // Nothing new to show: rebinding would only throw away where the list was scrolled to.
            if (ReferenceEquals(apps, _apps) && recentlyAdded.Select(a => a.Id).SequenceEqual(_recent.Select(a => a.Id)))
                return;

            _apps      = apps;
            _recent    = recentlyAdded.Select(a => a.AsRecentlyAdded()).ToList();
            _appsBound = false;

            CountText.Text = apps.Count == 1 ? "1 app" : $"{apps.Count} apps";
            UpdateLetterPicker();

            if (IsShown) BindApps();
        }

        private void BindApps()
        {
            if (_appsBound) return;
            _appsBound = true;

            // The index is name-sorted already, so the view only groups; groups come out in the
            // order their first item does, which puts Recently added on top.
            var view = new ListCollectionView(_recent.Concat(_apps).ToList());
            view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(AppEntry.Group)));
            AppsList.ItemsSource = view;
        }

        private void BuildLetterPicker()
        {
            foreach (char letter in Letters)
            {
                var button = new Button
                {
                    Style     = (Style)FindResource("FlatButtonStyle"),
                    Content   = letter.ToString(),
                    Tag       = letter.ToString(),
                    FontSize  = 15,
                    Width     = 44,
                    Height    = 40,
                    Padding   = new Thickness(0),
                    Focusable = false,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment   = VerticalAlignment.Center,
                };
                button.Click += (_, _) => JumpTo((string)button.Tag);
                LetterGrid.Children.Add(button);
            }
        }

        private void LetterPickerToggle_Click(object sender, RoutedEventArgs e)
        {
            bool show = LetterPicker.Visibility != Visibility.Visible;
            LetterPicker.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            e.Handled = true;
        }

        private void UpdateLetterPicker()
        {
            var present = new HashSet<string>(_apps.Select(a => a.FirstLetter), StringComparer.Ordinal);

            foreach (Button button in LetterGrid.Children)
            {
                bool any = present.Contains((string)button.Tag);
                button.IsEnabled = any;
                button.Opacity   = any ? 1.0 : 0.3;
            }
        }

        /// <summary>Scrolls the first app under <paramref name="letter"/> to the top and selects it.</summary>
        private void JumpTo(string letter)
        {
            var target = _apps.FirstOrDefault(a => a.FirstLetter == letter);
            if (target is null || _apps.Count == 0) return;

            // ScrollIntoView only scrolls as far as it must, so an item further down lands at the
            // bottom edge. Going to the end first means the way back up stops with it at the top.
            AppsList.ScrollIntoView(_apps[^1]);
            AppsList.UpdateLayout();
            AppsList.ScrollIntoView(target);
            AppsList.SelectedItem = target;
            LetterPicker.Visibility = Visibility.Collapsed;
        }

        // ── Show / hide ──────────────────────────────────────────────────────

        /// <summary>
        /// Shows the panel at <paramref name="bounds"/> (physical pixels) and slides its contents
        /// out from the menu's side. Cloaked until a frame is ready, for the same reason as the
        /// menu: the backdrop arrives whole, so the panel should too.
        /// </summary>
        /// <param name="fromLeft">True when the panel opens to the menu's right, so it slides rightwards.</param>
        internal void ShowAt(NativeMethods.RECT bounds, bool fromLeft)
        {
            new WindowInteropHelper(this).EnsureHandle();

            EnsureWindowStyles();
            Cloak(true);
            NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST,
                bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);

            ContentTranslate.BeginAnimation(TranslateTransform.XProperty, null);
            ContentTranslate.X = fromLeft ? SlideFromX : -SlideFromX;

            if (!IsShown)
            {
                IsShown = true;
                Show();
            }

            BindApps();
            AppsList.SelectedIndex = -1;
            LetterPicker.Visibility = Visibility.Collapsed;
            UpdateLayout();

            RevealOnNextFrame(fromLeft);
        }

        /// <summary>Uncloaks on the first rendered frame, or after a short wait regardless.</summary>
        private void RevealOnNextFrame(bool fromLeft)
        {
            EventHandler?    onFrame  = null;
            DispatcherTimer? watchdog = null;
            bool             revealed = false;

            void Reveal()
            {
                if (revealed) return;
                revealed = true;

                CompositionTarget.Rendering -= onFrame;
                watchdog?.Stop();

                if (!IsShown) return;

                Cloak(false);

                var slide = new DoubleAnimation(fromLeft ? SlideFromX : -SlideFromX, 0, TimeSpan.FromMilliseconds(SlideMs))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                slide.Completed += (_, _) => StopBlurTracking();

                TrackBlur();
                ContentTranslate.BeginAnimation(TranslateTransform.XProperty, slide);
            }

            onFrame = (_, _) => Reveal();
            CompositionTarget.Rendering += onFrame;

            watchdog = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(80) };
            watchdog.Tick += (_, _) => Reveal();
            watchdog.Start();
        }

        /// <summary>
        /// Streaks the contents by however far the slide carried them since the last frame, as the
        /// menu's own movements are.
        /// </summary>
        private void TrackBlur()
        {
            StopBlurTracking();

            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            double last  = ContentTranslate.X;

            _blurTracker = (_, _) =>
            {
                double x = ContentTranslate.X;
                _blur.Set((x - last) * scale, 0);
                last = x;
            };
            CompositionTarget.Rendering += _blurTracker;
        }

        private void StopBlurTracking()
        {
            if (_blurTracker is not null) CompositionTarget.Rendering -= _blurTracker;
            _blurTracker = null;
            _blur.Clear();
        }

        /// <summary>Puts the panel away at once. Cloaked first so the acrylic does not outlive it.</summary>
        public void HidePanel()
        {
            if (!IsShown) return;
            IsShown = false;

            StopBlurTracking();
            Cloak(true);
            Hide();
        }

        // ── Input ────────────────────────────────────────────────────────────

        private void AppsList_LeftClick(object sender, MouseButtonEventArgs e)
        {
            if (RowAt(e.OriginalSource) is not { DataContext: AppEntry app }) return;

            AppInvoked?.Invoke(this, app);
            e.Handled = true;
        }

        private void AppsList_RightClick(object sender, MouseButtonEventArgs e)
        {
            if (RowAt(e.OriginalSource) is not { DataContext: AppEntry app } row) return;

            AppsList.SelectedItem = app;
            ContextRequested?.Invoke(this, new AppContextRequest(app, row));
            e.Handled = true;
        }

        private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

        private static ListBoxItem? RowAt(object source)
        {
            var node = source as DependencyObject;
            while (node is not null and not ListBoxItem)
                node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
            return node as ListBoxItem;
        }
    }

    public sealed record AppContextRequest(AppEntry App, FrameworkElement Row);
}
