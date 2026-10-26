using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using NewStart.Effects;
using NewStart.Interop;
using NewStart.Models;

namespace NewStart
{
    public enum PowerAction { Lock, SignOut, Sleep, Restart, ShutDown }

    /// <summary>
    /// Lock, sign out, sleep, restart and shut down, in a tray that slides out of the menu's side
    /// level with it, top and bottom. Built as the All apps panel is — its own never-activated
    /// window wearing the menu's backdrop — and opened, placed and closed by the menu.
    /// </summary>
    public partial class PowerTray : Window
    {
        private const double SlideFromX = -18;
        private const double SlideMs    = 170;

        private readonly MotionBlur _blur;
        private EventHandler?       _blurTracker;

        private IntPtr _hwnd;

        /// <summary>One of the options was clicked. The menu carries it out.</summary>
        public event EventHandler<PowerAction>? ActionInvoked;

        public PowerTray()
        {
            InitializeComponent();
            _blur = new MotionBlur(PanelContent);
        }

        public bool IsShown { get; private set; }

        public IntPtr Handle => _hwnd;

        // ── Window plumbing (as AllAppsFlyout) ───────────────────────────────

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);

            _hwnd = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);

            EnsureWindowStyles();
            Cloak(true);
        }

        /// <summary>A frame for the backdrop, no caption buttons, never activated, out of Alt+Tab.</summary>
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

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WM_MOUSEACTIVATE) return IntPtr.Zero;

            handled = true;
            return new IntPtr(MA_NOACTIVATE);
        }

        /// <summary>Wears whatever the menu is wearing.</summary>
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

        // ── Show / hide ──────────────────────────────────────────────────────

        /// <summary>
        /// Shows the tray at <paramref name="bounds"/> (physical pixels) and slides its contents out
        /// of the menu's side. Cloaked until a frame is ready, so the backdrop never arrives empty.
        /// </summary>
        /// <param name="fromLeft">True when the tray opens to the menu's right, so it slides rightwards.</param>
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

            UpdateLayout();
            RevealOnNextFrame(fromLeft);
        }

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

        /// <summary>Puts the tray away at once. Cloaked first so the backdrop does not outlive it.</summary>
        public void HidePanel()
        {
            if (!IsShown) return;
            IsShown = false;

            StopBlurTracking();
            Cloak(true);
            Hide();
        }

        private void Row_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { CommandParameter: string name } &&
                Enum.TryParse(name, out PowerAction action))
            {
                ActionInvoked?.Invoke(this, action);
            }
        }
    }
}
