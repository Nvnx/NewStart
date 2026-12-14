using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using NewStart.Interop;
using NewStart.Services;

namespace NewStart
{
    /// <summary>
    /// "Report a bug": an optional note and email, and a log, sent to nvnx.dev the way BotBar and
    /// Monifocus send theirs. Only one is ever open. Closing it while a report is on its way keeps
    /// what was typed, so a failed send can be tried again without typing it out a second time.
    /// </summary>
    public partial class BugReportWindow : Window
    {
        private static BugReportWindow? _open;
        private static bool             _sending;
        private static (string Note, string Contact)? _draft;

        private readonly App _app;

        /// <summary>Opens the report window, or brings the open one forward.</summary>
        public static void ShowOrActivate()
        {
            if (_open is { } w)
            {
                if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
                w.Activate();
                return;
            }

            _open = new BugReportWindow();
            _open.Show();
            _open.Activate();
        }

        private BugReportWindow()
        {
            InitializeComponent();
            _app = (App)Application.Current;

            if (_draft is { } d)
            {
                NoteBox.Text    = d.Note;
                ContactBox.Text = d.Contact;
            }

            NoteBox.TextChanged    += (_, _) => NoteHint.Visibility    = NoteBox.Text.Length    == 0 ? Visibility.Visible : Visibility.Collapsed;
            ContactBox.TextChanged += (_, _) => ContactHint.Visibility = ContactBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            NoteHint.Visibility    = NoteBox.Text.Length    == 0 ? Visibility.Visible : Visibility.Collapsed;
            ContactHint.Visibility = ContactBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

            PreviewKeyDown += OnPreviewKeyDown;
            ContentRendered += (_, _) => NoteBox.Focus();

            Closed += (_, _) =>
            {
                _draft = _sending ? (NoteBox.Text, ContactBox.Text) : null;
                _app.ThemeService.Changed -= OnThemeChanged;
                _open = null;
            };

            _app.ThemeService.Changed += OnThemeChanged;

            if (_sending) ShowBusy();
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            ApplyFrame();
        }

        private void OnThemeChanged(object? sender, EventArgs e) => Dispatcher.InvokeAsync(ApplyFrame);

        /// <summary>A title bar that matches the theme (Windows 11; ignored before).</summary>
        private void ApplyFrame()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            int dark = _app.ThemeService.IsDark ? 1 : 0;
            NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        }

        // ── Input ────────────────────────────────────────────────────────────

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Return) return;

            // Ctrl+Enter anywhere, or Enter in the one-line email box, sends. Plain Enter in the
            // note is a new line.
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || ReferenceEquals(e.OriginalSource, ContactBox))
            {
                e.Handled = true;
                Submit();
            }
        }

        private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

        private void Send_Click(object sender, RoutedEventArgs e) => Submit();

        // ── Sending ──────────────────────────────────────────────────────────

        private void Submit()
        {
            if (_sending || !SendButton.IsEnabled || SendButton.Visibility != Visibility.Visible) return;

            string note    = NoteBox.Text.Trim();
            string contact = ContactBox.Text.Trim();

            if (note.Length > BugReportService.MessageMax)
            {
                Say($"The note is too long ({note.Length} of {BugReportService.MessageMax} characters).", warn: true);
                return;
            }

            if (contact.Length > BugReportService.ContactMax)
            {
                Say($"The email is too long (limit {BugReportService.ContactMax} characters).", warn: true);
                return;
            }

            _sending = true;
            ShowBusy();

            string details = _app.DescribeForReport();
            _ = SendAsync(note, contact, details);
        }

        /// <summary>
        /// Static, because the window can be closed while this runs; whichever report window is
        /// open when it finishes — this one, a new one, or none — hears how it went.
        /// </summary>
        private static async Task SendAsync(string note, string contact, string details)
        {
            string? error;
            try
            {
                error = await Task.Run(async () =>
                {
                    byte[] body = BugReportService.BuildBody(note, BugReportService.BuildLog(details), contact);
                    return await BugReportService.SendAsync(body).ConfigureAwait(false);
                });
            }
            catch (Exception ex)
            {
                LogService.Error("Preparing a bug report", ex);
                error = "Something went wrong while preparing the report.";
            }

            _sending = false;

            if (error is null)
            {
                LogService.Info("Bug report sent.");
                _draft = null;
            }
            else
            {
                LogService.Warn($"Bug report not sent: {error}");
            }

            if (_open is { } w)
            {
                w.ShowResult(error);
            }
            else if (error is null)
            {
                MessageBox.Show("Your bug report was sent. Thank you!", "NewStart",
                                MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                MessageBox.Show($"Your bug report wasn't sent: {error}\n\nOpen Report a bug to try again.",
                                "NewStart", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void ShowBusy()
        {
            SendButton.IsEnabled = false;
            Say("Sending…");
        }

        private void ShowResult(string? error)
        {
            if (error is null)
            {
                Say("✓  Report sent. Thank you!", success: true);
                SendButton.Visibility = Visibility.Collapsed;
                CancelButton.Content  = "Close";
                NoteBox.IsReadOnly    = true;
                ContactBox.IsReadOnly = true;
                CancelButton.Focus();
            }
            else
            {
                SendButton.IsEnabled = true;
                Say(error, error: true);
            }
        }

        private void Say(string text, bool warn = false, bool error = false, bool success = false)
        {
            StatusText.Text = text;
            StatusText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;

            if (success)    StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x3D, 0xBF, 0x6E));
            else if (error) StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xE8, 0x5C, 0x5C));
            else if (warn)  StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xE0, 0x9B, 0x2A));
            else            StatusText.SetResourceReference(ForegroundProperty, "SubtextBrush");
        }
    }
}
