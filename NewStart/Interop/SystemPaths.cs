using System.IO;
using System.Runtime.InteropServices;

// Every native library this app imports is a Windows one. Without this, a DllImport looks in the
// app's own folder first — a user-writable bin folder, for d3dcompiler_47.dll, which is not one of
// the KnownDLLs Windows always takes from System32.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace NewStart.Interop
{
    /// <summary>
    /// Full paths for the Windows tools the menu starts by name.
    /// <para>
    /// A bare "taskmgr.exe" handed to the shell is looked up in the current directory before the
    /// system folders, so whatever folder the app happened to be started from could supply its own
    /// copy. Resolving to System32 or the Windows folder first leaves nothing to look up.
    /// </para>
    /// </summary>
    internal static class SystemPaths
    {
        private static readonly string WindowsDirectory =
            Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        public static string PowerShell { get; } = Path.Combine(
            Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");

        /// <summary>
        /// <paramref name="target"/> with a bare system tool name (an .exe, .msc or .cpl with no
        /// folder) replaced by its full path; anything else, including names not found in the
        /// system folders, comes back unchanged.
        /// </summary>
        public static string Resolve(string target)
        {
            if (string.IsNullOrWhiteSpace(target) || target.IndexOfAny(PathMarks) >= 0) return target;

            var extension = Path.GetExtension(target);
            if (!extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) &&
                !extension.Equals(".msc", StringComparison.OrdinalIgnoreCase) &&
                !extension.Equals(".cpl", StringComparison.OrdinalIgnoreCase))
                return target;

            foreach (var folder in new[] { Environment.SystemDirectory, WindowsDirectory })
            {
                var full = Path.Combine(folder, target);
                if (File.Exists(full)) return full;
            }

            return target;
        }

        private static readonly char[] PathMarks = { '\\', '/', ':' };

        /// <summary>
        /// Windows Terminal's execution alias, or null when it is not installed. Only accepted
        /// while it is still the alias the Store put there (a reparse point), not a plain file
        /// dropped into that user-writable folder under the same name.
        /// </summary>
        public static string? WindowsTerminal
        {
            get
            {
                var alias = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    @"Microsoft\WindowsApps\wt.exe");

                try
                {
                    return File.Exists(alias) && File.GetAttributes(alias).HasFlag(FileAttributes.ReparsePoint)
                        ? alias
                        : null;
                }
                catch { return null; }
            }
        }
    }
}
