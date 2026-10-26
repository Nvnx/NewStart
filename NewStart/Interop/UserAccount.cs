using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace NewStart.Interop
{
    /// <summary>The signed-in user as Windows presents them: display name and account picture.</summary>
    internal static class UserAccount
    {
        private const int NameDisplay = 3;

        [DllImport("secur32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetUserNameEx(int nameFormat, StringBuilder buffer, ref uint size);

        /// <summary>
        /// "Jane Doe" for a Microsoft or domain account; null for a local account with no full name,
        /// where the login name is all there is. May block on a domain controller — not on the UI thread.
        /// </summary>
        public static string? DisplayName()
        {
            try
            {
                uint size = 256;
                var buffer = new StringBuilder((int)size);
                return GetUserNameEx(NameDisplay, buffer, ref size) && buffer.Length > 0 ? buffer.ToString() : null;
            }
            catch { return null; }
        }

        /// <summary>
        /// The account picture Settings → Accounts set, at the size nearest the footer's avatar.
        /// Windows records each size it rendered under the user's SID; null when there is none.
        /// </summary>
        public static string? PicturePath()
        {
            try
            {
                var sid = WindowsIdentity.GetCurrent().User?.Value;
                if (sid is null) return null;

                using var key = Registry.LocalMachine.OpenSubKey(
                    $@"SOFTWARE\Microsoft\Windows\CurrentVersion\AccountPicture\Users\{sid}");
                if (key is null) return null;

                foreach (var size in new[] { "Image64", "Image96", "Image48", "Image192" })
                    if (key.GetValue(size) is string path && File.Exists(path))
                        return path;
            }
            catch { /* the initial stays */ }

            return null;
        }
    }
}
