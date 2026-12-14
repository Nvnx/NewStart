using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using NewStart.Services;

namespace NewStart.Interop
{
    /// <summary>
    /// The recent and frequent files Windows keeps for an app: what its taskbar jump list shows.
    /// Read through the shell's own list of them, keyed by the app's AppUserModelID, which is the
    /// same AppsFolder name the index already holds for every app.
    /// <para>
    /// Those lists are only half of a jump list. What an app publishes for itself — Chrome's New
    /// window, Terminal's profiles, VS Code's recent folders — has no API to read it back, and
    /// lives in a file of its own, see <see cref="Tasks"/>.
    /// </para>
    /// </summary>
    internal static class JumpLists
    {
        public sealed record Item(string Name, string Path, string Arguments = "", string WorkingDirectory = "",
                                  bool IsFolder = false);

        private enum Adlt { Recent = 0, Frequent = 1 }

        [ComImport, Guid("3c594f9f-9f30-47a1-979a-c9e83d3d0a06"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IApplicationDocumentLists
        {
            void SetAppID([MarshalAs(UnmanagedType.LPWStr)] string pszAppID);

            [PreserveSig]
            int GetList(Adlt listType, uint cItemsDesired, [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
                        [MarshalAs(UnmanagedType.Interface)] out object ppv);
        }

        [ComImport, Guid("92CA9DCD-5622-4bba-A805-5E9F541BD8C9"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IObjectArray
        {
            void GetCount(out uint pcObjects);

            [PreserveSig]
            int GetAt(uint uiIndex, [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
                      [MarshalAs(UnmanagedType.Interface)] out object ppv);
        }

        [ComImport, Guid("86bec222-30f2-47e0-9f25-60d11cd75c28"), ClassInterface(ClassInterfaceType.None)]
        private class ApplicationDocumentLists { }

        private static readonly Guid IID_IObjectArray = new("92CA9DCD-5622-4bba-A805-5E9F541BD8C9");
        private static readonly Guid IID_IShellItem   = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

        private const uint SIGDN_NORMALDISPLAY = 0x00000000;
        private const uint SIGDN_FILESYSPATH   = 0x80058000;

        /// <summary>
        /// Up to <paramref name="count"/> files the app opened lately, newest first, or its most
        /// used ones when it keeps no recent list. Only files that are still there.
        /// </summary>
        public static List<Item> For(string appId, int count)
        {
            var items = Read(appId, Adlt.Recent, count);
            return items.Count > 0 ? items : Read(appId, Adlt.Frequent, count);
        }

        private static List<Item> Read(string appId, Adlt kind, int count)
        {
            var items = new List<Item>();
            if (string.IsNullOrWhiteSpace(appId)) return items;

            // Released by hand rather than left to the finaliser: this runs each time a jump list
            // is opened, and every call left the list and its array alive on the shell thread.
            object? lists = null, found = null;

            try
            {
                lists = new ApplicationDocumentLists();
                ((IApplicationDocumentLists)lists).SetAppID(appId);

                // Asked for more than shown: some entries are links or are gone, and are skipped.
                if (((IApplicationDocumentLists)lists).GetList(kind, (uint)(count * 2), IID_IObjectArray, out found) != 0 ||
                    found is not IObjectArray array)
                    return items;

                array.GetCount(out uint total);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                for (uint i = 0; i < total && items.Count < count; i++)
                {
                    if (array.GetAt(i, IID_IShellItem, out object entry) != 0) continue;
                    if (entry is not IShellItem item)
                    {
                        if (entry is not null && Marshal.IsComObject(entry)) Marshal.ReleaseComObject(entry);
                        continue;
                    }

                    try
                    {
                        string? path = DisplayName(item, SIGDN_FILESYSPATH);
                        if (path is null || !seen.Add(path)) continue;

                        // Taken on trust on a share: asking an offline one blocks the shell thread.
                        bool remote   = IconService.IsNetworkPath(path);
                        bool isFolder = !remote && Directory.Exists(path);
                        if (!remote && !isFolder && !File.Exists(path)) continue;

                        string name = DisplayName(item, SIGDN_NORMALDISPLAY) ?? System.IO.Path.GetFileName(path);
                        items.Add(new Item(name, path, IsFolder: isFolder));
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(item);
                    }
                }
            }
            catch (Exception ex)
            {
                LogService.Debug($"Jump list for {appId}: {ex.Message}");
            }
            finally
            {
                if (found is not null && Marshal.IsComObject(found)) Marshal.ReleaseComObject(found);
                if (lists is not null && Marshal.IsComObject(lists)) Marshal.ReleaseComObject(lists);
            }

            return items;
        }

        // ── What the app published ───────────────────────────────────────────

        [ComImport, Guid("00000109-0000-0000-C000-000000000046"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPersistStream
        {
            void GetClassID(out Guid classId);
            [PreserveSig] int IsDirty();
            void Load(IStream stream);
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            void GetCount(out uint count);
            void GetAt(uint index, out PropertyKey key);
            void GetValue(ref PropertyKey key, out PropVariant value);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PropertyKey
        {
            public Guid Format;
            public uint Id;
        }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct PropVariant
        {
            [FieldOffset(0)] public ushort Type;
            [FieldOffset(8)] public IntPtr Pointer;
            [FieldOffset(8)] public short Bool;
        }

        private const ushort VT_LPWSTR = 31, VT_BOOL = 11;

        [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);
        [DllImport("shlwapi.dll")] private static extern IStream? SHCreateMemStream(byte[] data, uint size);

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        private static extern int SHLoadIndirectString(string source, StringBuilder output, int size, IntPtr reserved);

        /// <summary>The first bytes of every shell link: its size, then its class id.</summary>
        private static readonly byte[] LinkHeader =
        {
            0x4C, 0, 0, 0, 0x01, 0x14, 0x02, 0, 0, 0, 0, 0, 0xC0, 0, 0, 0, 0, 0, 0, 0x46,
        };

        private static readonly ulong[] CrcTable = BuildCrcTable();

        private static ulong[] BuildCrcTable()
        {
            var table = new ulong[256];
            for (uint i = 0; i < 256; i++)
            {
                ulong c = i;
                for (int bit = 0; bit < 8; bit++) c = (c & 1) != 0 ? (c >> 1) ^ 0x92C64265D32139A4UL : c >> 1;
                table[i] = c;
            }
            return table;
        }

        /// <summary>The name Windows gives an app's jump list files: a CRC-64 of its upper-cased id.</summary>
        private static string FileNameFor(string appId)
        {
            ulong crc = ulong.MaxValue;
            foreach (byte b in Encoding.Unicode.GetBytes(appId.ToUpperInvariant()))
                crc = CrcTable[(byte)(crc ^ b)] ^ (crc >> 8);
            return crc.ToString("x");
        }

        /// <summary>
        /// Up to <paramref name="count"/> of the entries the app put on its own jump list, in its
        /// order. The file has no published format, but each entry in it is a whole shell link, so
        /// the links are found by their header and the shell is left to read them.
        /// </summary>
        public static List<Item> Tasks(string appId, int count)
        {
            var items = new List<Item>();
            if (string.IsNullOrWhiteSpace(appId)) return items;

            try
            {
                string file = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    @"Microsoft\Windows\Recent\CustomDestinations",
                    FileNameFor(appId) + ".customDestinations-ms");

                if (!File.Exists(file)) return items;

                byte[] data = File.ReadAllBytes(file);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                // One stream over the whole file, moved to each link in turn. Slicing the array
                // for every link copied the rest of the file each time.
                if (SHCreateMemStream(data, (uint)data.Length) is not { } stream) return items;

                try
                {
                    for (int at = 0; items.Count < count; at += LinkHeader.Length)
                    {
                        int found = data.AsSpan(at).IndexOf(LinkHeader);
                        if (found < 0) break;
                        at += found;

                        stream.Seek(at, 0 /* STREAM_SEEK_SET */, IntPtr.Zero);

                        if (ReadLink(stream) is { } item && seen.Add(item.Name + "|" + item.Arguments))
                            items.Add(item);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(stream);
                }
            }
            catch (Exception ex)
            {
                LogService.Debug($"Jump list tasks for {appId}: {ex.Message}");
            }

            return items;
        }

        private static Item? ReadLink(IStream stream)
        {
            object link = new ShellLink();
            try
            {
                ((IPersistStream)link).Load(stream);
                return ReadLink(link);
            }
            catch
            {
                return null;   // one damaged entry should not cost the rest of the list
            }
            finally
            {
                Marshal.ReleaseComObject(link);
            }
        }

        private static Item? ReadLink(object link)
        {
            var shell      = (IShellLinkW)link;
            var properties = (IPropertyStore)link;

            // Separators are links too, with nothing to open.
            if (ReadBool(properties, SeparatorKey)) return null;

            var path = new StringBuilder(1024);
            shell.GetPath(path, path.Capacity, IntPtr.Zero, 0);
            if (path.Length == 0) return null;

            var arguments = new StringBuilder(4096);
            shell.GetArguments(arguments, arguments.Capacity);

            var folder = new StringBuilder(1024);
            shell.GetWorkingDirectory(folder, folder.Capacity);

            string? title = ReadText(properties, TitleKey);
            if (string.IsNullOrWhiteSpace(title))
            {
                var description = new StringBuilder(1024);
                shell.GetDescription(description, description.Capacity);
                title = description.ToString();
            }

            title = Resolve(title);
            if (string.IsNullOrWhiteSpace(title)) title = System.IO.Path.GetFileNameWithoutExtension(path.ToString());

            return new Item(title, path.ToString(), arguments.ToString(), folder.ToString());
        }

        private static PropertyKey TitleKey => new()
        {
            Format = new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9"), Id = 2,
        };

        private static PropertyKey SeparatorKey => new()
        {
            Format = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = 6,
        };

        private static string? ReadText(IPropertyStore store, PropertyKey key)
        {
            store.GetValue(ref key, out var value);
            try     { return value.Type == VT_LPWSTR ? Marshal.PtrToStringUni(value.Pointer) : null; }
            finally { PropVariantClear(ref value); }
        }

        private static bool ReadBool(IPropertyStore store, PropertyKey key)
        {
            store.GetValue(ref key, out var value);
            try     { return value.Type == VT_BOOL && value.Bool != 0; }
            finally { PropVariantClear(ref value); }
        }

        /// <summary>Titles are often a reference into a resource file, starting with an @.</summary>
        private static string Resolve(string? title)
        {
            if (string.IsNullOrEmpty(title) || title[0] != '@') return title ?? string.Empty;

            var text = new StringBuilder(512);
            return SHLoadIndirectString(title, text, text.Capacity, IntPtr.Zero) == 0 ? text.ToString() : string.Empty;
        }

        private static string? DisplayName(IShellItem item, uint form)
        {
            if (item.GetDisplayName(form, out IntPtr text) != 0 || text == IntPtr.Zero) return null;

            try     { return Marshal.PtrToStringUni(text); }
            finally { Marshal.FreeCoTaskMem(text); }
        }
    }
}
