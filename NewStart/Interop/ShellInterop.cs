using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace NewStart.Interop
{
    // ── Shell COM interfaces ─────────────────────────────────────────────────

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItem
    {
        [PreserveSig]
        int BindToHandler(IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid bhid,
                          [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IntPtr ppv);
        [PreserveSig] int GetParent(out IShellItem ppsi);
        [PreserveSig] int GetDisplayName(uint sigdnName, out IntPtr ppszName);
        [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig] int Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport, Guid("70629033-e363-4a28-a567-0db78006e6d7"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IEnumShellItems
    {
        [PreserveSig] int Next(uint celt, out IShellItem rgelt, out uint pceltFetched);
        [PreserveSig] int Skip(uint celt);
        [PreserveSig] int Reset();
        [PreserveSig] int Clone(out IEnumShellItems ppenum);
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(NativeMethods.SIZE size, int flags, out IntPtr phbm);
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport, Guid("0000010B-0000-0000-C000-000000000046"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string? pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046"), ClassInterface(ClassInterfaceType.None)]
    internal class ShellLink { }

    [ComImport, Guid("000214e4-0000-0000-c000-000000000046"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFO pici);
        [PreserveSig] int GetCommandString(UIntPtr idCmd, uint uType, IntPtr pReserved,
                                           [MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, uint cchMax);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CMINVOKECOMMANDINFO
    {
        public int    cbSize;
        public int    fMask;
        public IntPtr hwnd;
        public IntPtr lpVerb;        // an ANSI canonical verb name, or MAKEINTRESOURCE(offset)
        public IntPtr lpParameters;
        public IntPtr lpDirectory;
        public int    nShow;
        public int    dwHotKey;
        public IntPtr hIcon;
    }

    // ── Shell helpers ────────────────────────────────────────────────────────

    internal static class Shell
    {
        /// <summary>Virtual folder listing every installed app, Win32 and packaged alike.</summary>
        public const string AppsFolder = "shell:AppsFolder";

        public static readonly Guid IID_IShellItem      = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");
        public static readonly Guid IID_IEnumShellItems = new("70629033-e363-4a28-a567-0db78006e6d7");
        public static readonly Guid BHID_EnumItems      = new("94f60519-2850-4924-aa5a-d15e84868039");

        public const uint SIGDN_NORMALDISPLAY          = 0x00000000;
        public const uint SIGDN_PARENTRELATIVEPARSING  = 0x80018001;
        public const uint SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000;
        public const uint SIGDN_FILESYSPATH            = 0x80058000;

        public const int SIIGBF_RESIZETOFIT   = 0x00;
        public const int SIIGBF_BIGGERSIZEOK  = 0x01;
        public const int SIIGBF_ICONONLY      = 0x04;
        public const int SIIGBF_SCALEUP       = 0x100;

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void SHCreateItemFromParsingName(
            [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
            IntPtr pbc,
            [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out object ppv);

        public static IShellItem? CreateItem(string parsingName)
        {
            try
            {
                SHCreateItemFromParsingName(parsingName, IntPtr.Zero, IID_IShellItem, out object item);
                return item as IShellItem;
            }
            catch
            {
                return null;
            }
        }

        public static string? GetDisplayName(IShellItem item, uint sigdn)
        {
            IntPtr ptr = IntPtr.Zero;
            try
            {
                if (item.GetDisplayName(sigdn, out ptr) != 0 || ptr == IntPtr.Zero) return null;
                return Marshal.PtrToStringUni(ptr);
            }
            catch { return null; }
            finally
            {
                if (ptr != IntPtr.Zero) Marshal.FreeCoTaskMem(ptr);
            }
        }

        /// <summary>Enumerates the children of a shell folder. Must run on <see cref="ShellWorker"/>.</summary>
        public static List<IShellItem> EnumerateChildren(IShellItem folder)
        {
            var children = new List<IShellItem>();

            if (folder.BindToHandler(IntPtr.Zero, BHID_EnumItems, IID_IEnumShellItems, out IntPtr raw) != 0 ||
                raw == IntPtr.Zero)
                return children;

            IEnumShellItems enumerator;
            try   { enumerator = (IEnumShellItems)Marshal.GetObjectForIUnknown(raw); }
            catch { return children; }
            finally { Marshal.Release(raw); }

            try
            {
                while (enumerator.Next(1, out IShellItem child, out uint fetched) == 0 && fetched == 1)
                    children.Add(child);
            }
            finally
            {
                Marshal.FinalReleaseComObject(enumerator);
            }

            return children;
        }

        /// <summary>
        /// Renders a shell item's icon at <paramref name="size"/> device pixels, preserving the
        /// alpha channel. Must run on <see cref="ShellWorker"/>.
        /// </summary>
        public static BitmapSource? GetIcon(IShellItem item, int size)
        {
            if (item is not IShellItemImageFactory factory) return null;

            IntPtr hbitmap = IntPtr.Zero;
            try
            {
                int hr = factory.GetImage(
                    new NativeMethods.SIZE { cx = size, cy = size },
                    SIIGBF_ICONONLY | SIIGBF_BIGGERSIZEOK,
                    out hbitmap);

                if (hr != 0 || hbitmap == IntPtr.Zero) return null;
                return BitmapFromHBitmap(hbitmap);
            }
            catch { return null; }
            finally
            {
                if (hbitmap != IntPtr.Zero) NativeMethods.DeleteObject(hbitmap);
            }
        }

        public static BitmapSource? GetIcon(string parsingName, int size)
        {
            var item = CreateItem(parsingName);
            if (item is null) return null;
            try   { return GetIcon(item, size); }
            finally { Marshal.FinalReleaseComObject(item); }
        }

        /// <summary>
        /// Copies a 32bpp DIB section into a frozen Pbgra32 BitmapSource. Going through the raw
        /// bits (rather than Imaging.CreateBitmapSourceFromHBitmap) is what keeps the alpha channel,
        /// so icons do not come out with black corners.
        /// </summary>
        private static BitmapSource? BitmapFromHBitmap(IntPtr hbitmap)
        {
            var dib = new NativeMethods.DIBSECTION();
            int written = NativeMethods.GetObject(hbitmap, Marshal.SizeOf<NativeMethods.DIBSECTION>(), ref dib);

            if (written < Marshal.SizeOf<NativeMethods.DIBSECTION>() ||
                dib.dsBm.bmBits == IntPtr.Zero ||
                dib.dsBm.bmBitsPixel != 32)
                return null;

            int width  = dib.dsBm.bmWidth;
            int height = Math.Abs(dib.dsBmih.biHeight);
            if (width <= 0 || height <= 0) return null;

            int stride = width * 4;
            var pixels = new byte[stride * height];
            Marshal.Copy(dib.dsBm.bmBits, pixels, 0, pixels.Length);

            // A positive biHeight means bottom-up rows; flip them so the icon is not upside down.
            if (dib.dsBmih.biHeight > 0)
            {
                var flipped = new byte[pixels.Length];
                for (int row = 0; row < height; row++)
                    Buffer.BlockCopy(pixels, (height - 1 - row) * stride, flipped, row * stride, stride);
                pixels = flipped;
            }

            var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
            bitmap.Freeze();
            return bitmap;
        }

        // ── Context-menu verbs ───────────────────────────────────────────────

        private static readonly Guid BHID_SFUIObject = new("3981e225-f559-11d3-8e3a-00c04f6837d5");
        private static readonly Guid IID_IContextMenu = new("000214e4-0000-0000-c000-000000000046");

        private const uint CMF_NORMAL   = 0x0;
        private const uint GCS_VERBW    = 0x4;
        private const int  SW_SHOWNORMAL = 1;

        [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll")] private static extern bool   DestroyMenu(IntPtr hmenu);
        [DllImport("user32.dll")] private static extern int    GetMenuItemCount(IntPtr hmenu);
        [DllImport("user32.dll")] private static extern uint   GetMenuItemID(IntPtr hmenu, int pos);

        /// <summary>
        /// True when the shell offers <paramref name="verb"/> on the item — the canonical,
        /// language-independent name ("Uninstall", "RunAs"), not the menu text. Asking the shell
        /// rather than guessing is what keeps Uninstall off apps Windows will not remove, such as
        /// Settings. Must run on <see cref="ShellWorker"/>.
        /// </summary>
        public static bool HasVerb(string parsingName, string verb) =>
            WithContextMenu(parsingName, (menu, hmenu) =>
            {
                const uint first = 1;
                var name = new StringBuilder(256);

                for (int i = 0, n = GetMenuItemCount(hmenu); i < n; i++)
                {
                    uint id = GetMenuItemID(hmenu, i);
                    if (id == uint.MaxValue || id < first) continue;   // submenu or separator

                    name.Clear();
                    if (menu.GetCommandString((UIntPtr)(id - first), GCS_VERBW, IntPtr.Zero, name, (uint)name.Capacity) == 0 &&
                        string.Equals(name.ToString(), verb, StringComparison.OrdinalIgnoreCase))
                        return true;
                }

                return false;
            });

        /// <summary>
        /// Runs <paramref name="verb"/> on the item exactly as choosing it from Explorer's menu would,
        /// with any UI the shell shows owned by <paramref name="owner"/>. Must run on <see cref="ShellWorker"/>.
        /// </summary>
        public static bool InvokeVerb(string parsingName, string verb, IntPtr owner) =>
            WithContextMenu(parsingName, (menu, _) =>
            {
                IntPtr ansiVerb = Marshal.StringToHGlobalAnsi(verb);
                try
                {
                    var info = new CMINVOKECOMMANDINFO
                    {
                        cbSize = Marshal.SizeOf<CMINVOKECOMMANDINFO>(),
                        hwnd   = owner,
                        lpVerb = ansiVerb,
                        nShow  = SW_SHOWNORMAL,
                    };
                    return menu.InvokeCommand(ref info) == 0;
                }
                finally { Marshal.FreeHGlobal(ansiVerb); }
            });

        private static bool WithContextMenu(string parsingName, Func<IContextMenu, IntPtr, bool> use)
        {
            var item = CreateItem(parsingName);
            if (item is null) return false;

            IntPtr hmenu = IntPtr.Zero;
            IContextMenu? menu = null;

            try
            {
                if (item.BindToHandler(IntPtr.Zero, BHID_SFUIObject, IID_IContextMenu, out IntPtr raw) != 0 || raw == IntPtr.Zero)
                    return false;

                try   { menu = (IContextMenu)Marshal.GetObjectForIUnknown(raw); }
                finally { Marshal.Release(raw); }

                // A handler only knows its verbs once it has been asked to build its menu.
                hmenu = CreatePopupMenu();
                if (hmenu == IntPtr.Zero || menu.QueryContextMenu(hmenu, 0, 1, 0x7FFF, CMF_NORMAL) < 0) return false;

                return use(menu, hmenu);
            }
            catch { return false; }
            finally
            {
                if (hmenu != IntPtr.Zero) DestroyMenu(hmenu);
                if (menu is not null) Marshal.FinalReleaseComObject(menu);
                Marshal.FinalReleaseComObject(item);
            }
        }

        /// <summary>Resolves a .lnk shortcut to its target path, or null on failure.</summary>
        public static string? ResolveLnkTarget(string lnkPath)
        {
            IShellLinkW? link = null;
            try
            {
                link = (IShellLinkW)new ShellLink();
                ((IPersistFile)link).Load(lnkPath, 0);
                var sb = new StringBuilder(260);
                link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                return sb.Length > 0 ? sb.ToString() : null;
            }
            catch { return null; }
            finally
            {
                // Released on failure too: a shortcut that will not load used to leak its ShellLink,
                // once per broken entry in Recent Items, every time the menu closed.
                if (link is not null) Marshal.FinalReleaseComObject(link);
            }
        }
    }

    /// <summary>
    /// Single background thread that owns every shell COM call, so the UI thread never blocks on
    /// the shell and requests are serialised instead of spawning a thread apiece.
    /// <para>
    /// It is an STA thread running a real message loop. Most shell coclasses — ShellLink above all
    /// — are apartment-threaded, and creating them from an MTA thread hands back a proxy whose
    /// interfaces frequently refuse to marshal. Hosting them in our own STA keeps every call direct,
    /// and the pump means any shell extension that marshals back to us is serviced rather than
    /// deadlocking.
    /// </para>
    /// </summary>
    internal static class ShellWorker
    {
        private static readonly Dispatcher Dispatcher;

        static ShellWorker()
        {
            using var ready = new ManualResetEventSlim(false);
            Dispatcher? dispatcher = null;

            var thread = new Thread(() =>
            {
                dispatcher = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
            })
            {
                IsBackground = true,
                Name         = "ShellWorker",
                Priority     = ThreadPriority.BelowNormal,
            };

            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();

            ready.Wait();
            Dispatcher = dispatcher!;
        }

        public static bool IsCurrent => Dispatcher.CheckAccess();

        public static Task<T> Run<T>(Func<T> work, CancellationToken ct = default)
        {
            if (ct.IsCancellationRequested) return Task.FromCanceled<T>(ct);

            return Dispatcher.InvokeAsync(() =>
            {
                ct.ThrowIfCancellationRequested();
                return work();
            }).Task;
        }

        public static Task Run(Action work, CancellationToken ct = default) =>
            Run<object?>(() => { work(); return null; }, ct);
    }
}
