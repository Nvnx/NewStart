using System.Drawing;
using System.Windows;
using StartMenuHost.Hooks;
using StartMenuHost.Services;
using WinForms = System.Windows.Forms;

namespace StartMenuHost
{
    public partial class App : System.Windows.Application
    {
        private WinForms.NotifyIcon? _trayIcon;
        private KeyboardHook?        _hook;
        private StartMenuWindow?     _startMenu;
        private SettingsWindow?      _settingsWindow;

        public SettingsService SettingsService { get; } = new();

        // ────────────────────────────────────────────────────────────────────
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            SettingsService.Load();
            BuildTrayIcon();
            if (SettingsService.Settings.EnableReplacement)
                InstallHook();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _trayIcon?.Dispose();
            _hook?.Dispose();
            base.OnExit(e);
        }

        // ── Tray icon ────────────────────────────────────────────────────────
        private void BuildTrayIcon()
        {
            var menu = new WinForms.ContextMenuStrip();
            menu.Items.Add("Open Settings",  null, (_, _) => OpenSettings());
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add("Restart",        null, (_, _) => Restart());
            menu.Items.Add("Exit",           null, (_, _) => ExitApp());

            _trayIcon = new WinForms.NotifyIcon
            {
                Icon             = SystemIcons.Application,
                Text             = "Start Menu Host",
                Visible          = true,
                ContextMenuStrip = menu
            };
            _trayIcon.DoubleClick += (_, _) => OpenSettings();
        }

        // ── Keyboard hook ────────────────────────────────────────────────────
        private void InstallHook()
        {
            try
            {
                _hook = new KeyboardHook();
                _hook.WinKeyPressed += (_, _) => Dispatcher.Invoke(ToggleStartMenu);
                _hook.Install();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Could not install keyboard hook:\n{ex.Message}\n\nThe app will run without Win-key interception.",
                    "Start Menu Host", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        public void ReloadHook()
        {
            _hook?.Uninstall();
            _hook?.Dispose();
            _hook = null;

            if (SettingsService.Settings.EnableReplacement)
                InstallHook();
        }

        // ── Start menu toggle ────────────────────────────────────────────────
        public void ToggleStartMenu()
        {
            if (_startMenu == null || !_startMenu.IsVisible)
                ShowStartMenu();
            else
                _startMenu.AnimateClose();
        }

        public void ShowStartMenu()
        {
            if (_startMenu == null)
            {
                _startMenu = new StartMenuWindow();
                _startMenu.Deactivated += (_, _) => _startMenu.AnimateClose();
            }
            _startMenu.PositionWindow();
            _startMenu.Show();
            _startMenu.Activate();
            _startMenu.AnimateOpen();
        }

        // ── Actions ──────────────────────────────────────────────────────────
        private void OpenSettings()
        {
            if (_settingsWindow == null || !_settingsWindow.IsLoaded)
                _settingsWindow = new SettingsWindow();

            _settingsWindow.Show();
            _settingsWindow.Activate();
        }

        private void Restart()
        {
            var exe = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
            if (exe != null)
                System.Diagnostics.Process.Start(exe);
            ExitApp();
        }

        private void ExitApp()
        {
            _trayIcon?.Dispose();
            _hook?.Dispose();
            Shutdown();
        }
    }
}
