using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using NewStart.Interop;
using NewStart.Models;
using NewStart.Services;

namespace NewStart
{
    /// <summary>
    /// The right-click menu for the taskbar's Start button and the footer's Windows button. It
    /// starts out as the entries Windows shows on a right-click of its own Start button (Win+X),
    /// less "Shut down or sign out"; what it holds and in what order is chosen in Settings.
    /// </summary>
    public partial class StartMenuWindow
    {
        private void WindowsStart_RightClick(object sender, MouseButtonEventArgs e)
        {
            ShowWinXMenu(fromTaskbar: false);
            e.Handled = true;
        }

        /// <summary>
        /// Opens the menu above the footer's Windows button, or, for a right-click on the taskbar's
        /// Start button, where the pointer is — the menu itself need not be open for that.
        /// </summary>
        public void ShowWinXMenu(bool fromTaskbar)
        {
            var menu = new ContextMenu();

            foreach (var key in Settings.WinXItems)
            {
                if (key == WinXEntry.Divider)
                {
                    // Only ever between two entries: hiding entries can leave one with nothing beside it.
                    if (menu.Items.Count > 0 && menu.Items[^1] is not Separator) menu.Items.Add(new Separator());
                }
                else if (WinXEntry.Find(key) is { IsAvailable: true } entry)
                {
                    menu.Items.Add(WinXItem(entry.Label, () => Open(entry)));
                }
            }

            if (menu.Items.Count > 0 && menu.Items[^1] is Separator) menu.Items.RemoveAt(menu.Items.Count - 1);

            // Everything unticked: a way back to the setting beats a right-click that does nothing.
            if (menu.Items.Count == 0) menu.Items.Add(WinXItem("Choose what goes here…", OpenSettings));

            if (fromTaskbar)
            {
                menu.Placement = PlacementMode.MousePoint;
            }
            else
            {
                GuardDeactivation(menu);
                menu.PlacementTarget = WindowsStartButton;
                menu.Placement       = PlacementMode.Top;
            }

            menu.IsOpen = true;
        }

        /// <summary>An entry that puts the menu away, if it is open, before doing what it says.</summary>
        private MenuItem WinXItem(string header, Action action) => MenuItemFor(header, () =>
        {
            if (IsMenuOpen) Dismiss(animated: true, reason: "launch");
            action();
        });

        private static void OpenSettings() => ((App)Application.Current).OpenSettings();

        private static void Open(WinXEntry entry)
        {
            switch (entry.Key)
            {
                case "Terminal":      OpenTerminal(elevated: false); return;
                case "TerminalAdmin": OpenTerminal(elevated: true);  return;
                case "NewStart":      OpenSettings();                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo(SystemPaths.Resolve(entry.Target), entry.Arguments ?? string.Empty)
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                LogService.Warn($"Could not open {entry.Target}: {ex.Message}");
            }
        }

        /// <summary>Windows Terminal, or PowerShell where Terminal is not installed.</summary>
        private static void OpenTerminal(bool elevated)
        {
            // Full paths only: this may run elevated, so nothing is left for a search to find.
            foreach (var exe in new[] { SystemPaths.WindowsTerminal, SystemPaths.PowerShell })
            {
                if (exe is null) continue;

                try
                {
                    var start = new ProcessStartInfo(exe) { UseShellExecute = true };
                    if (elevated) start.Verb = "runas";
                    Process.Start(start);
                    return;
                }
                catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
                {
                    return;   // the user said no to the elevation prompt
                }
                catch (Exception ex)
                {
                    LogService.Warn($"Could not open {exe}: {ex.Message}");
                }
            }
        }
    }
}
