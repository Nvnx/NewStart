using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Threading;
using NewStart.Interop;
using NewStart.Models;
using NewStart.Services;
using WinForms = System.Windows.Forms;

namespace NewStart.Hooks
{
    /// <summary>
    /// Puts this app's logo on the taskbar's Start button in place of the Windows one.
    /// <para>
    /// Explorer draws that button itself and offers no way to change its picture, so a small window
    /// is laid over the picture instead: the taskbar's own colour, read from the screen on either
    /// side, with the logo on top. Clicks fall straight through it, nothing is loaded into Explorer,
    /// and it goes when this process does, however that ends.
    /// </para>
    /// <para>
    /// Two threads, because the windows are owned by the taskbar to stay directly above it, and
    /// Explorer may send them messages at any time. The one that owns them only ever pumps; asking
    /// Explorer where the button is, which can block, happens on the other.
    /// </para>
    /// </summary>
    internal sealed class StartButtonLogo : IDisposable
    {
        private const int IdleMs   = 120;   // between looks while nothing changes
        private const int BusyMs   = 15;    // while the button is moving or its highlight fading
        private const int SettleMs = 400;   // how long after a change it stays busy
        private const int FindMs   = 2000;  // between searches for taskbars and their buttons
        private const int RetryMs  = 1000;  // between tries at attaching to a taskbar that refused

        /// <summary>What is on one taskbar.</summary>
        private sealed class Spot
        {
            public required IntPtr Taskbar;
            public AutomationElement? Button;
            public Patch?    Window;        // window thread only
            public volatile IntPtr Handle;  // that window's, for the tracker to look at
            public volatile bool   Refused; // the taskbar would not take it; tried again at RetryAt
            public long      RetryAt;
            public Rectangle Bounds;
            public Color     Left, Right;
            public bool      HasColour;
            public (Rectangle, Color, Color, StartLogoStyle)? Shown;
        }

        private readonly Dispatcher _windows;
        private readonly ManualResetEventSlim _stop = new(false);
        private volatile StartLogoStyle _style;

        public StartButtonLogo(StartLogoStyle style)
        {
            _style = style;

            using var ready = new ManualResetEventSlim(false);
            Dispatcher? dispatcher = null;

            var windows = new Thread(() =>
            {
                SetThreadDpiAwarenessContext(PerMonitorV2);
                dispatcher = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
            })
            { IsBackground = true, Name = "StartButtonLogo" };
            windows.SetApartmentState(ApartmentState.STA);
            windows.Start();
            ready.Wait();
            _windows = dispatcher!;

            new Thread(Track) { IsBackground = true, Name = "StartButtonLogo tracker" }.Start();
        }

        /// <summary>Which logo to show. Picked up within a moment.</summary>
        public StartLogoStyle Style { get => _style; set => _style = value; }

        // ── Following the button ─────────────────────────────────────────────

        private void Track()
        {
            // Physical pixels throughout, whatever each display is scaled to.
            SetThreadDpiAwarenessContext(PerMonitorV2);

            var  spots     = new List<Spot>();
            long nextFind  = 0;
            long busyUntil = 0;

            while (true)
            {
                long now = Environment.TickCount64;

                try
                {
                    if (now >= nextFind)
                    {
                        nextFind = now + FindMs;
                        Find(spots);
                    }

                    foreach (var spot in spots)
                        if (Look(spot)) busyUntil = now + SettleMs;
                }
                catch (Exception ex)
                {
                    LogService.Debug($"Start button logo: {ex.Message}");
                }

                if (_stop.Wait(now < busyUntil ? BusyMs : IdleMs)) return;
            }
        }

        /// <summary>Takes in taskbars that have appeared and lets go of any that are gone, as after Explorer restarts.</summary>
        private void Find(List<Spot> spots)
        {
            var taskbars = Taskbar.Windows().ToList();

            foreach (var gone in spots.Where(s => !taskbars.Contains(s.Taskbar)).ToList())
            {
                spots.Remove(gone);
                _windows.InvokeAsync(() => gone.Window?.DestroyHandle());
            }

            foreach (var hwnd in taskbars)
            {
                var spot = spots.Find(s => s.Taskbar == hwnd);
                if (spot is null) spots.Add(spot = new Spot { Taskbar = hwnd });

                spot.Button ??= Taskbar.FindStartButton(hwnd);
            }
        }

        /// <summary>Brings one taskbar's logo up to date. True if anything about it had changed.</summary>
        private bool Look(Spot spot)
        {
            if (spot.Refused)
            {
                long now = Environment.TickCount64;
                if (now < spot.RetryAt) return false;
                spot.RetryAt = now + RetryMs;
                spot.Shown   = null;
            }

            var button = Rectangle.Empty;

            if (spot.Button is not null)
            {
                try
                {
                    var b = spot.Button.Current.BoundingRectangle;
                    if (!b.IsEmpty) button = new Rectangle((int)b.X, (int)b.Y, (int)b.Width, (int)b.Height);
                }
                catch (ElementNotAvailableException)
                {
                    spot.Button = null;   // looked up afresh on the next search
                }
            }

            if (button.Width < 12 || button.Height < 12 || !NativeMethods.IsWindowVisible(spot.Taskbar) ||
                IsCovered(spot.Taskbar, button))
                return Hide(spot);

            // The Windows logo takes up to three fifths of the button; this covers it with a little over.
            int side = (int)Math.Round(Math.Min(button.Width, button.Height) * 0.66);
            spot.Bounds = new Rectangle(button.X + (button.Width - side + 1) / 2,
                                        button.Y + (button.Height - side) / 2, side, side);

            ReadColours(spot);
            if (!spot.HasColour) return Hide(spot);

            var want = (spot.Bounds, spot.Left, spot.Right, _style);
            if (spot.Shown == want && Fits(spot.Handle, spot.Taskbar))
            {
                KeepAbove(spot);

                // A click may be coming, and with it the taskbar rising over the logo.
                return NativeMethods.GetCursorPos(out var at) && button.Contains(at.X, at.Y);
            }
            spot.Shown = want;

            _windows.InvokeAsync(() =>
            {
                if (_stop.IsSet) return;
                try
                {
                    if (!Attach(spot)) return;

                    using var image = Render(want.Item1.Width, want.Item4, want.Item2, want.Item3);
                    spot.Window!.Show(image, want.Item1.Location);
                }
                catch (Exception ex)
                {
                    if (!spot.Refused) LogService.Warn($"Start button logo: {ex.Message}");
                    spot.Refused = true;
                }
            });
            return true;
        }

        /// <summary>
        /// Makes sure there is a window that can sit on its taskbar. Window thread only.
        /// <para>
        /// While the shell's Start is up, and sometimes for long after, the primary taskbar is in a
        /// layer above every ordinary window. A window it already owned goes up with it, though it
        /// loses its owner on the way; one made then stays below for good. So a window that is in
        /// the wrong layer is thrown away and another made, again and again until one takes.
        /// </para>
        /// </summary>
        private static bool Attach(Spot spot)
        {
            if (spot.Window is null || spot.Window.Handle == IntPtr.Zero) spot.Window = new Patch(spot.Taskbar);

            if (!Fits(spot.Window.Handle, spot.Taskbar))
            {
                spot.Window.DestroyHandle();
                spot.Window = new Patch(spot.Taskbar);
            }

            if (Fits(spot.Window.Handle, spot.Taskbar))
            {
                if (spot.Refused) LogService.Info("Start button logo: attached to the taskbar after all.");
                spot.Handle  = spot.Window.Handle;
                spot.Refused = false;
                return true;
            }

            spot.Handle = IntPtr.Zero;
            spot.Window.DestroyHandle();
            spot.Window = null;

            if (!spot.Refused) LogService.Info("Start button logo: the taskbar is raised and would not take it; trying again until it does.");
            spot.Refused = true;
            return false;
        }

        /// <summary>Owned by the taskbar, or raised to the same layer along with it.</summary>
        private static bool Fits(IntPtr logo, IntPtr taskbar)
        {
            if (logo == IntPtr.Zero) return false;
            if (GetWindow(logo, GW_OWNER) == taskbar) return true;

            return GetWindowBand(logo, out uint mine) && GetWindowBand(taskbar, out uint its) &&
                   mine == its && its != OrdinaryBand;
        }

        /// <summary>
        /// Puts the logo back directly above its taskbar if something has lifted the taskbar over
        /// it. Directly above and no higher, so it never shows through whatever covers the taskbar.
        /// </summary>
        private void KeepAbove(Spot spot)
        {
            IntPtr logo = spot.Handle;
            if (logo == IntPtr.Zero) return;

            IntPtr above = IntPtr.Zero;

            if (GetWindowBand(spot.Taskbar, out uint band) && band != OrdinaryBand)
            {
                // Windows leaves raised windows out when asked what is above what, so this goes by
                // whether the logo can be seen.
                if (IsShowing(spot)) return;
            }
            else
            {
                // Walks up from the taskbar. Bounded, as the order can change underneath.
                above = GetWindow(spot.Taskbar, GW_HWNDPREV);
                IntPtr next = above;
                for (int i = 0; i < 1000 && next != IntPtr.Zero; i++, next = GetWindow(next, GW_HWNDPREV))
                    if (next == logo) return;
            }

            _windows.InvokeAsync(() => NativeMethods.SetWindowPos(
                logo, above == IntPtr.Zero ? NativeMethods.HWND_TOPMOST : above, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE |
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER));
        }

        /// <summary>Whether the middle of the logo's top right piece is on screen in its own colour.</summary>
        private static bool IsShowing(Spot spot)
        {
            IntPtr screen = GetDC(IntPtr.Zero);
            if (screen == IntPtr.Zero) return true;
            try
            {
                var  at    = Marker(spot.Bounds.Width);
                uint pixel = GetPixel(screen, spot.Bounds.Left + at.X, spot.Bounds.Top + at.Y);
                return pixel == CLR_INVALID || IsNear(pixel, spot.Shown?.Item4 == StartLogoStyle.Cream ? Cream : Teal);
            }
            finally { ReleaseDC(IntPtr.Zero, screen); }
        }

        private static bool IsNear(uint pixel, Color colour)
        {
            var p = ColorTranslator.FromWin32((int)pixel);
            return Math.Abs(p.R - colour.R) <= 3 && Math.Abs(p.G - colour.G) <= 3 && Math.Abs(p.B - colour.B) <= 3;
        }

        private bool Hide(Spot spot)
        {
            if (spot.Shown is null) return false;
            spot.Shown = null;
            _windows.InvokeAsync(() => spot.Window?.Hide());
            return true;
        }

        /// <summary>
        /// Whether the shell has put the taskbar away and something else is where its Start button
        /// was. Goes by what is there and not by the foreground window: a video full-screen on one
        /// display stays so while the user works on another, and the logo was left on top of it.
        /// The logo itself is never what is found, as clicks fall through it.
        /// </summary>
        private static bool IsCovered(IntPtr taskbar, Rectangle button) =>
            (NativeMethods.GetWindowLong(taskbar, NativeMethods.GWL_EXSTYLE) & NativeMethods.WS_EX_TOPMOST) == 0 &&
            GetAncestor(WindowFromPoint(new NativeMethods.POINT
            {
                X = button.X + button.Width / 2,
                Y = button.Y + button.Height / 2
            }), GA_ROOT) != taskbar;

        /// <summary>
        /// Reads the button's colour just outside the patch on both sides, highlight included. Left
        /// as it was while something else covers the button, whose colour it would be instead, and
        /// while something see-through does, such as the shadow under the menu: that falls on the
        /// patch as well, and would be counted twice.
        /// </summary>
        private static void ReadColours(Spot spot)
        {
            int y = spot.Bounds.Top + spot.Bounds.Height / 2;
            int left = spot.Bounds.Left - 2, right = spot.Bounds.Right + 1;

            if (!OnTaskbar(left) || !OnTaskbar(right)) return;

            IntPtr screen = GetDC(IntPtr.Zero);
            if (screen == IntPtr.Zero) return;
            try
            {
                uint l = GetPixel(screen, left, y), r = GetPixel(screen, right, y);
                if (l == CLR_INVALID || r == CLR_INVALID) return;

                // The patch's own corner, which is known to have been drawn in the left colour.
                if (spot.Shown is { } shown && shown.Item1 == spot.Bounds &&
                    !IsNear(GetPixel(screen, spot.Bounds.Left, spot.Bounds.Top), shown.Item2)) return;

                spot.Left      = ColorTranslator.FromWin32((int)l);
                spot.Right     = ColorTranslator.FromWin32((int)r);
                spot.HasColour = true;
            }
            finally { ReleaseDC(IntPtr.Zero, screen); }

            bool OnTaskbar(int x) =>
                GetAncestor(WindowFromPoint(new NativeMethods.POINT { X = x, Y = y }), GA_ROOT) == spot.Taskbar;
        }

        // ── Drawing ──────────────────────────────────────────────────────────

        // The logo's outlines, as in Resources/NewStart.svg before scaling: 602 across, centred here.
        private const float Span = 602f, CentreX = 966f, CentreY = 814.5f;

        private static readonly PointF[] TopLeft     = { new(797, 546), new(988, 657), new(966, 746), new(940, 798), new(735, 798) };
        private static readonly PointF[] BottomLeft  = { new(728, 831), new(940, 831), new(927, 906), new(899, 1020), new(665, 1083) };
        private static readonly PointF[] TopRight    = { new(1033, 609), new(1267, 546), new(1204, 798), new(1088, 798), new(1002, 735) };
        private static readonly PointF[] BottomRight = { new(1089, 831), new(1196, 831), new(1133, 1082), new(944, 972), new(956, 923) };
        private static readonly PointF[] Arrow       = { new(874, 689), new(966, 746), new(1058, 814.5f), new(927, 906), new(827, 947), new(930, 814.5f) };

        internal static readonly Color Blue  = Color.FromArgb(0x3B, 0x76, 0xF6);
        internal static readonly Color Teal  = Color.FromArgb(0x14, 0xC4, 0xE0);
        internal static readonly Color Cream = Color.FromArgb(0xF4, 0xE8, 0xD0);

        /// <summary>A pixel well inside the logo's top right piece, for a patch this wide.</summary>
        internal static Point Marker(int side)
        {
            float scale = (side - 1) / Span;
            return new Point((int)((1120 - CentreX) * scale + side / 2f), (int)((680 - CentreY) * scale + side / 2f));
        }

        /// <summary>
        /// The logo on a square of the taskbar's colour. As in the small sizes of the .ico, the gap
        /// across the middle sits on whole pixels and the arrow stands clear of the pieces round it.
        /// </summary>
        internal static Bitmap Render(int side, StartLogoStyle style, Color left, Color right)
        {
            var image = new Bitmap(side, side, PixelFormat.Format32bppPArgb);
            using var g = Graphics.FromImage(image);

            // A touch wider than the square, or the brush wraps round at its edge.
            using var back = new LinearGradientBrush(new RectangleF(-1, 0, side + 2, side), left, right,
                                                     LinearGradientMode.Horizontal);
            g.FillRectangle(back, 0, 0, side, side);

            using var blue = new SolidBrush(style == StartLogoStyle.Cream ? Cream : Blue);
            using var teal = new SolidBrush(style == StartLogoStyle.Cream ? Cream : Teal);

            int   gap    = Math.Max(1, (int)Math.Round(side * 0.065));
            float middle = side / 2f + ((side - gap) % 2 != 0 ? 0.5f : 0f);
            float scale  = (side - 1) / Span;

            PointF[] Place(PointF[] shape) => Array.ConvertAll(shape, p =>
                new PointF((p.X - CentreX) * scale + side / 2f, (p.Y - CentreY) * scale + middle));

            g.SmoothingMode   = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.FillPolygon(blue, Place(TopLeft));
            g.FillPolygon(blue, Place(BottomLeft));
            g.FillPolygon(blue, Place(BottomRight));
            g.FillPolygon(teal, Place(TopRight));

            g.SmoothingMode = SmoothingMode.None;
            g.FillRectangle(back, 0, middle - gap / 2f, side, gap);

            g.SmoothingMode = SmoothingMode.AntiAlias;
            var arrow = Place(Arrow);
            using (var clear = new Pen(back, side * 0.1f) { LineJoin = LineJoin.Round }) g.DrawPolygon(clear, arrow);
            g.FillPolygon(teal, arrow);

            return image;
        }

        /// <summary>The window over one Start button. Never takes the mouse or the focus.</summary>
        private sealed class Patch : WinForms.NativeWindow
        {
            public Patch(IntPtr taskbar) => CreateHandle(new WinForms.CreateParams
            {
                Caption = Taskbar.LogoWindowTitle,
                Parent  = taskbar,   // for a popup, its owner: kept above it, and destroyed with it
                Style   = WS_POPUP,
                ExStyle = NativeMethods.WS_EX_LAYERED | WS_EX_TRANSPARENT | NativeMethods.WS_EX_NOACTIVATE |
                          NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_TOPMOST,
            });

            public void Show(Bitmap image, Point at)
            {
                IntPtr dc = CreateCompatibleDC(IntPtr.Zero), bitmap = image.GetHbitmap(Color.FromArgb(0));
                IntPtr before = SelectObject(dc, bitmap);
                try
                {
                    var position = new NativeMethods.POINT { X = at.X, Y = at.Y };
                    var size     = new NativeMethods.SIZE { cx = image.Width, cy = image.Height };
                    var origin   = new NativeMethods.POINT();
                    var blend    = new BLENDFUNCTION { SourceConstantAlpha = 255, AlphaFormat = AC_SRC_ALPHA };

                    UpdateLayeredWindow(Handle, IntPtr.Zero, ref position, ref size, dc, ref origin, 0, ref blend, ULW_ALPHA);
                }
                finally
                {
                    SelectObject(dc, before);
                    NativeMethods.DeleteObject(bitmap);
                    NativeMethods.DeleteDC(dc);
                }

                if (!NativeMethods.IsWindowVisible(Handle)) NativeMethods.ShowWindow(Handle, SW_SHOWNOACTIVATE);
            }

            public void Hide() => NativeMethods.ShowWindow(Handle, SW_HIDE);
        }

        public void Dispose()
        {
            if (_stop.IsSet) return;
            _stop.Set();

            // Ending the thread destroys its windows. Not waited for: nothing depends on when.
            _windows.BeginInvokeShutdown(DispatcherPriority.Send);
        }

        // ── Native ───────────────────────────────────────────────────────────

        private const int  WS_POPUP          = unchecked((int)0x80000000);
        private const int  WS_EX_TRANSPARENT = 0x00000020;
        private const int  SW_HIDE           = 0;
        private const int  SW_SHOWNOACTIVATE = 4;
        private const uint GA_ROOT           = 2;
        private const uint GW_HWNDPREV       = 3;
        private const uint GW_OWNER          = 4;
        private const uint OrdinaryBand      = 1;   // ZBID_DESKTOP
        private const uint CLR_INVALID       = 0xFFFFFFFF;
        private const uint ULW_ALPHA         = 2;
        private const byte AC_SRC_ALPHA      = 1;

        private static readonly IntPtr PerMonitorV2 = new(-4);

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        [DllImport("user32.dll")]
        private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(NativeMethods.POINT point);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hwnd, uint which);

        /// <summary>The layer a window is in. Undocumented, but exported since Windows 8.</summary>
        [DllImport("user32.dll")]
        private static extern bool GetWindowBand(IntPtr hwnd, out uint band);

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr screen, ref NativeMethods.POINT position,
            ref NativeMethods.SIZE size, IntPtr source, ref NativeMethods.POINT origin, uint key,
            ref BLENDFUNCTION blend, uint flags);

        [DllImport("gdi32.dll")]
        private static extern uint GetPixel(IntPtr dc, int x, int y);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr dc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    }
}
