using System.Diagnostics;
using System.Windows.Threading;

namespace NewStart.Interop
{
    /// <summary>
    /// Calls back on the UI thread once per refresh of a given monitor, for as long as it is
    /// running — the clock the menu's animations step to.
    /// <para>
    /// CompositionTarget.Rendering is no such clock. It is raised whenever WPF renders, and moving
    /// a window partly off the display makes WPF render again; stepping the slide from it fed
    /// itself, and an opening of 280ms came out as anything from 40 to over a thousand steps, in
    /// bursts and stalls, none of them in time with the screen. Each step here is one refresh.
    /// </para>
    /// <para>
    /// The wait is on the display's own vertical blank, through the kernel thunk the DirectX
    /// runtime uses, falling back to DwmFlush and finally to sleeping a period. A dedicated thread
    /// does the waiting so the UI thread never blocks on it; ticks it cannot hand over because the
    /// last one is still queued are dropped rather than piled up.
    /// </para>
    /// </summary>
    internal sealed class VBlankTicker : IDisposable
    {
        private readonly Dispatcher     _dispatcher;
        private readonly Action<long>   _onFrame;
        private readonly AutoResetEvent _wake = new(false);

        private Thread?       _thread;
        private volatile bool _running;
        private volatile bool _disposed;
        private int           _pending;
        private long          _latest;      // the newest blank
        private long          _delivered;   // the last one handed over; UI thread only
        private IntPtr        _monitor;

        // Owned by the ticker thread.
        private IntPtr _openedFor;
        private uint   _adapter;
        private uint   _source;
        private bool   _kmtFailed;

        public VBlankTicker(Dispatcher dispatcher, Action<long> onFrame)
        {
            _dispatcher = dispatcher;
            _onFrame    = onFrame;
        }

        /// <summary>
        /// The refresh interval, measured from the waits themselves; 60Hz until the first few
        /// have been timed. Read from any thread.
        /// </summary>
        public double PeriodMs { get; private set; } = 1000.0 / 60;

        /// <summary>
        /// Starts ticking to <paramref name="monitor"/>'s refresh. Each tick passes the
        /// <see cref="Stopwatch"/> timestamp of the blank it follows.
        /// </summary>
        public void Start(IntPtr monitor)
        {
            if (_disposed) return;

            _monitor = monitor;
            _running = true;

            if (_thread is null)
            {
                _thread = new Thread(Run)
                {
                    IsBackground = true,
                    Name         = "VBlank",
                    Priority     = ThreadPriority.AboveNormal
                };
                _thread.Start();
            }

            _wake.Set();
        }

        public void Stop() => _running = false;

        public void Dispose()
        {
            _disposed = true;
            _running  = false;
            _wake.Set();
        }

        private void Run()
        {
            long last      = 0;
            int  longWaits = 0;

            while (!_disposed)
            {
                if (!_running)
                {
                    last = 0;
                    _wake.WaitOne();
                    continue;
                }

                WaitForBlank();
                long now = Stopwatch.GetTimestamp();

                if (last != 0)
                {
                    double ms = (now - last) * 1000.0 / Stopwatch.Frequency;

                    // One far longer than the rest is a blank slept through, not a slower display;
                    // several running are.
                    if (ms > PeriodMs * 1.5 && longWaits < 4) longWaits++;
                    else
                    {
                        longWaits = 0;
                        if (ms is > 2 and < 50) PeriodMs = PeriodMs * 0.8 + ms * 0.2;
                    }
                }
                last = now;

                if (!_running) continue;
                Volatile.Write(ref _latest, now);
                if (Interlocked.Exchange(ref _pending, 1) != 0) continue;

                _dispatcher.BeginInvoke(DispatcherPriority.Send, () =>
                {
                    Volatile.Write(ref _pending, 0);

                    // The newest blank, not the one this was queued for: run late, it would step to
                    // a moment already past and then again at once to the present, two moves in one
                    // refresh.
                    long blank = Volatile.Read(ref _latest);
                    if (!_running || blank == _delivered) return;

                    _delivered = blank;
                    _onFrame(blank);
                });
            }

            CloseAdapter();
        }

        private void WaitForBlank()
        {
            if (!_kmtFailed && EnsureAdapter())
            {
                var wait = new NativeMethods.D3DKMT_WAITFORVERTICALBLANKEVENT
                {
                    hAdapter      = _adapter,
                    VidPnSourceId = _source
                };
                if (NativeMethods.D3DKMTWaitForVerticalBlankEvent(ref wait) == 0) return;

                _kmtFailed = true;
                CloseAdapter();
            }

            long start = Stopwatch.GetTimestamp();
            int  hr    = -1;
            try { hr = NativeMethods.DwmFlush(); } catch { /* dwmapi missing: sleep instead */ }

            // DwmFlush returns at once when DWM has nothing to compose; never spin on it.
            double waited = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
            if (hr != 0 || waited < 2) Thread.Sleep(Math.Max(1, (int)(PeriodMs - waited)));
        }

        /// <summary>Opens the adapter driving the current monitor, reopening when it changes.</summary>
        private bool EnsureAdapter()
        {
            var monitor = _monitor;
            if (_adapter != 0 && monitor == _openedFor) return true;

            CloseAdapter();
            _openedFor = monitor;

            var info = new NativeMethods.MONITORINFOEX
            {
                cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MONITORINFOEX>()
            };
            if (monitor == IntPtr.Zero || !NativeMethods.GetMonitorInfoEx(monitor, ref info)) return false;

            IntPtr hdc = NativeMethods.CreateDC(null, info.szDevice, null, IntPtr.Zero);
            if (hdc == IntPtr.Zero) return false;

            try
            {
                var open = new NativeMethods.D3DKMT_OPENADAPTERFROMHDC { hDc = hdc };
                if (NativeMethods.D3DKMTOpenAdapterFromHdc(ref open) != 0) return false;

                _adapter = open.hAdapter;
                _source  = open.VidPnSourceId;
                return true;
            }
            finally
            {
                NativeMethods.DeleteDC(hdc);
            }
        }

        private void CloseAdapter()
        {
            if (_adapter == 0) return;

            var close = new NativeMethods.D3DKMT_CLOSEADAPTER { hAdapter = _adapter };
            NativeMethods.D3DKMTCloseAdapter(ref close);
            _adapter = 0;
        }
    }
}
