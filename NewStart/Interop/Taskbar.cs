namespace NewStart.Interop
{
    /// <summary>
    /// The shell's taskbars, and whether the pointer is on one.
    /// <para>
    /// Used to tell a click apart from the shell acting on its own. Several of the signals this app
    /// works from say only that something happened to the shell's Start menu, not who asked for it;
    /// the pointer resting on a taskbar at that instant is what makes it the user.
    /// </para>
    /// </summary>
    internal static class Taskbar
    {
        /// <summary>
        /// Every taskbar on the desktop: the primary, then one per additional display.
        /// <para>
        /// Found with FindWindow rather than EnumWindows, which on this build of Windows does not
        /// return the primary taskbar at all — the same blindness that hides the Start menu's own
        /// windows from it.
        /// </para>
        /// </summary>
        public static IEnumerable<IntPtr> Windows()
        {
            IntPtr primary = NativeMethods.FindWindow(NativeMethods.ShellTrayClass, null);
            if (primary != IntPtr.Zero) yield return primary;

            IntPtr next = IntPtr.Zero;

            while (true)
            {
                next = NativeMethods.FindWindowEx(IntPtr.Zero, next,
                                                  NativeMethods.ShellSecondaryTrayClass, null);
                if (next == IntPtr.Zero) yield break;

                yield return next;
            }
        }

        /// <summary>The taskbar on <paramref name="monitor"/>, or zero if that display has none.</summary>
        public static IntPtr OnMonitor(IntPtr monitor)
        {
            foreach (var hwnd in Windows())
                if (NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST) == monitor)
                    return hwnd;

            return IntPtr.Zero;
        }

        /// <summary>
        /// Brings <paramref name="taskbar"/> to the top of the z-order, as the shell's own Start
        /// does: over a full-screen window the shell has dropped the taskbar out of the topmost
        /// band, and a menu that rises out of a taskbar nobody can see rises out of nothing.
        /// </summary>
        /// <returns>
        /// True if the taskbar had been demoted and this raised it, so the caller knows to put it
        /// back with <see cref="Lower"/> afterwards.
        /// </returns>
        public static bool Raise(IntPtr taskbar)
        {
            if (taskbar == IntPtr.Zero) return false;

            bool wasTopmost = (NativeMethods.GetWindowLong(taskbar, NativeMethods.GWL_EXSTYLE) &
                               NativeMethods.WS_EX_TOPMOST) != 0;

            NativeMethods.SetWindowPos(taskbar, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                                       NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE |
                                       NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);

            return !wasTopmost;
        }

        /// <summary>
        /// Undoes <see cref="Raise"/>: tucks <paramref name="taskbar"/> back beneath
        /// <paramref name="behind"/>, out of the topmost band. The shell does not always do this
        /// itself when the full-screen window takes the foreground back, and a taskbar left over a
        /// video or a game is worse than one that never came up.
        /// </summary>
        public static void Lower(IntPtr taskbar, IntPtr behind)
        {
            if (taskbar == IntPtr.Zero || behind == IntPtr.Zero) return;

            NativeMethods.SetWindowPos(taskbar, behind, 0, 0, 0, 0,
                                       NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE |
                                       NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER);
        }

        /// <summary>True while the mouse pointer is over any taskbar.</summary>
        public static bool ContainsCursor()
        {
            if (!NativeMethods.GetCursorPos(out var cursor)) return false;

            foreach (var hwnd in Windows())
            {
                if (!NativeMethods.GetWindowRect(hwnd, out var rect)) continue;

                if (cursor.X >= rect.Left && cursor.X < rect.Right &&
                    cursor.Y >= rect.Top  && cursor.Y < rect.Bottom)
                    return true;
            }

            return false;
        }
    }
}
