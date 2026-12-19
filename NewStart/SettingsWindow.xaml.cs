using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using NewStart.Interop;
using NewStart.Models;
using NewStart.Services;

namespace NewStart
{
    /// <summary>
    /// One page, a heading per part of the menu and a row per setting — there are not enough of
    /// them to need pages of their own — dressed in the menu's own materials: its backdrop and
    /// tint, its search pill, its letter headers and footer band. Every change
    /// takes effect as it is made — there is no Save — so what the menu does is always what this
    /// window shows. Typed values wait for a pause in the typing, so an address half-pasted is
    /// never what gets applied.
    /// </summary>
    public partial class SettingsWindow : Window
    {
        private readonly App             _app;
        private readonly SettingsService _settings;
        private readonly DispatcherTimer _typingPause;

        private bool   _loading;
        private Hotkey _hotkey = Hotkey.None;

        private const string HotkeyPrompt = "Select, then press keys";

        public SettingsWindow()
        {
            InitializeComponent();

            _app      = (App)Application.Current;
            _settings = _app.SettingsService;

            _typingPause = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _typingPause.Tick += (_, _) =>
            {
                _typingPause.Stop();
                Apply();
            };

            string version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "dev";
            VersionText.Text = $"NewStart {version}";

            // Where the log is, so it can be found without going looking.
            if (!string.IsNullOrEmpty(LogService.Path)) LogCard.Description += " " + LogService.Path;

            BuildSections();
            LayoutSections();
            LoadFromSettings();
            RefreshProfiles();
            WireChanges();

            _app.ThemeService.Changed += OnThemeChanged;
            _settings.Changed         += OnThemeChanged;
            _settings.Changed         += OnSettingsSaved;
            _settings.Replaced        += OnSettingsReplaced;
            Activated += (_, _) =>
            {
                RefreshProfiles();
                // The height is dragged in the menu, which may have happened since this was shown.
                ResetHeightButton.IsEnabled = _settings.Settings.MenuHeight > 0;
            };
            Closed += (_, _) =>
            {
                _app.ThemeService.Changed -= OnThemeChanged;
                _settings.Changed         -= OnThemeChanged;
                _settings.Changed         -= OnSettingsSaved;
                _settings.Replaced        -= OnSettingsReplaced;
                if (_typingPause.IsEnabled) Apply();
            };

            StateChanged += (_, _) => FitToMaximised();
            PageScroll.SizeChanged += (_, e) => { if (e.WidthChanged) LayoutSections(); };
        }

        // ── Window ───────────────────────────────────────────────────────────

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            ApplyFrame();
        }

        private void OnThemeChanged(object? sender, EventArgs e) => Dispatcher.InvokeAsync(ApplyFrame);

        /// <summary>
        /// The menu's materials: the backdrop it is set to use, under the same tint. Where that
        /// backdrop is solid the tint is opaque on its own (see ThemeService); where it is refused,
        /// the window falls back to a plain surface rather than bare glass.
        /// </summary>
        private void ApplyFrame()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            int dark = _app.ThemeService.IsDark ? 1 : 0;
            NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

            var mode = _settings.Settings.Backdrop;
            int type = mode switch
            {
                BackdropMode.Mica  => NativeMethods.DWMSBT_MAINWINDOW,
                BackdropMode.Solid => NativeMethods.DWMSBT_NONE,
                _                  => NativeMethods.DWMSBT_TRANSIENTWINDOW,
            };
            bool granted = NativeMethods.DwmSetWindowAttribute(
                hwnd, NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE, ref type, sizeof(int)) == 0;

            if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
                target.BackgroundColor = Colors.Transparent;

            if (granted || mode == BackdropMode.Solid) SetResourceReference(BackgroundProperty, "WindowTintBrush");
            else                                       SetResourceReference(BackgroundProperty, "SurfaceBrush");
        }

        /// <summary>
        /// A maximised window with its frame drawn by us hangs over the screen edge by the width of
        /// the border it no longer shows; pad it back in so nothing is cut off.
        /// </summary>
        private void FitToMaximised()
        {
            var border = SystemParameters.WindowResizeBorderThickness;
            RootGrid.Margin = WindowState == WindowState.Maximized
                ? new Thickness(border.Left + 4, border.Top + 4, border.Right + 4, border.Bottom + 4)
                : new Thickness(0);
        }

        // ── Sections and columns ────────────────────────────────────────────

        /// <summary>From this much room up, the sections sit in two columns rather than one.</summary>
        private const double TwoColumnWidth = 1180;
        private const double ColumnGap      = 32;
        private const double OneColumnMax   = 820;

        /// <summary>Each heading with the settings under it, in reading order.</summary>
        private readonly List<StackPanel> _sections = new();

        private bool _twoColumns;

        /// <summary>
        /// Gathers the page, written out in XAML as one long list, into a panel per heading, so
        /// whole sections can be moved between columns without a setting ever parted from its
        /// heading.
        /// </summary>
        private void BuildSections()
        {
            var items = SettingsList.Children.Cast<UIElement>().ToList();
            SettingsList.Children.Clear();
            SettingsList.Visibility = Visibility.Collapsed;

            StackPanel? section = null;

            foreach (var item in items)
            {
                if (section is null || IsHeading(item))
                {
                    section = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
                    _sections.Add(section);
                }

                section.Children.Add(item);
            }
        }

        private static bool IsHeading(UIElement element) =>
            element is ContentControl { Content: string } && element is not Controls.SettingsCard;

        /// <summary>
        /// One column in a narrow window; two in a wide one, split where the left has about half
        /// the height, so the sections still read down the left and then down the right.
        /// </summary>
        private void LayoutSections()
        {
            if (_sections.Count == 0) return;

            double available = PageScroll.ActualWidth - PageColumn.Margin.Left - PageColumn.Margin.Right;
            _twoColumns = available >= TwoColumnWidth;

            PageColumn.MaxWidth = _twoColumns ? double.PositiveInfinity : OneColumnMax;
            SectionGrid.ColumnDefinitions[1].Width = new GridLength(_twoColumns ? ColumnGap : 0);
            SectionGrid.ColumnDefinitions[2].Width = _twoColumns ? new GridLength(1, GridUnitType.Star) : new GridLength(0);

            LeftColumn.Children.Clear();
            RightColumn.Children.Clear();

            var shown = _sections.Where(s => s.Visibility == Visibility.Visible).ToList();

            if (!_twoColumns)
            {
                foreach (var section in shown) LeftColumn.Children.Add(section);
                return;
            }

            double width = Math.Max(1, (available - ColumnGap) / 2);
            var heights  = shown.Select(s =>
            {
                s.Measure(new Size(width, double.PositiveInfinity));
                return s.DesiredSize.Height;
            }).ToList();

            double half = heights.Sum() / 2, left = 0;
            bool   right = false;

            for (int i = 0; i < shown.Count; i++)
            {
                // Over to the right once the left is at least half full — or would be pushed
                // further past half by this section than it falls short without it.
                if (!right && i > 0 && left + heights[i] / 2 > half) right = true;

                if (right) RightColumn.Children.Add(shown[i]);
                else
                {
                    LeftColumn.Children.Add(shown[i]);
                    left += heights[i];
                }
            }
        }

        // ── Find ─────────────────────────────────────────────────────────────

        /// <summary>
        /// Narrows the page to the settings whose name or explanation mentions what was typed,
        /// each still under its heading so it is clear what part of the menu it belongs to.
        /// </summary>
        private void FindBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_sections.Count == 0) return;

            FindPlaceholder.Visibility = FindBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            string query = FindBox.Text.Trim();
            bool   all   = query.Length == 0;

            bool any = false;

            foreach (var section in _sections)
            {
                bool hits = false;

                foreach (UIElement child in section.Children)
                {
                    if (child is Controls.SettingsCard card)
                    {
                        bool hit = all || Mentions(card.Header, query) || Mentions(card.Description, query);
                        card.Visibility = hit ? Visibility.Visible : Visibility.Collapsed;
                        hits |= hit;
                    }
                    else if (!IsHeading(child))
                    {
                        child.Visibility = all ? Visibility.Visible : Visibility.Collapsed;
                    }
                }

                section.Visibility = hits ? Visibility.Visible : Visibility.Collapsed;
                any |= hits;
            }

            LayoutSections();
            NoMatches.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
            PageScroll.ScrollToTop();
        }

        private static bool Mentions(string? text, string query) =>
            text?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;

        private void FindBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || FindBox.Text.Length == 0) return;

            FindBox.Text = string.Empty;
            e.Handled = true;
        }

        // ── Footer ───────────────────────────────────────────────────────────

        // ── Log ──────────────────────────────────────────────────────────────

        private void OpenLog_Click(object sender, RoutedEventArgs e) => _app.OpenLog();

        private void ReportBug_Click(object sender, RoutedEventArgs e) => _app.OpenBugReport();

        private void CheckUpdates_Click(object sender, RoutedEventArgs e) => _ = _app.CheckForUpdatesAsync(asked: true);

        /// <summary>Explorer, open on the logs folder with the current log selected.</summary>
        private void ShowLogFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var start = System.IO.File.Exists(LogService.Path)
                    ? new System.Diagnostics.ProcessStartInfo(NewStart.Interop.SystemPaths.Resolve("explorer.exe"), $"/select,\"{LogService.Path}\"")
                    : new System.Diagnostics.ProcessStartInfo(LogService.Directory) { UseShellExecute = true };

                System.Diagnostics.Process.Start(start);
            }
            catch (Exception ex)
            {
                MaintenanceStatus.Text = $"Could not open the logs folder: {ex.Message}";
            }
        }

        private void ShowMenu_Click(object sender, RoutedEventArgs e) => _app.ShowStartMenu();

        // ── Load ─────────────────────────────────────────────────────────────

        private void LoadFromSettings()
        {
            _loading = true;

            var s = _settings.Settings;

            EnableReplacementCheck.IsChecked  = s.EnableReplacement;
            ReplaceStartButtonCheck.IsChecked = s.ReplaceStartButton;
            _hotkey = Hotkey.Parse(s.Hotkey);
            ShowHotkey();

            VerboseLoggingCheck.IsChecked   = s.VerboseLogging;
            StartWithWindowsCheck.IsChecked = s.StartWithWindows;
            CheckForUpdatesCheck.IsChecked  = s.CheckForUpdates;
            ShowRecommendedCheck.IsChecked  = s.ShowRecommended;
            ShowWindowsStartButtonCheck.IsChecked = s.ShowWindowsStartButton;
            ShowAccountCheck.IsChecked      = s.ShowAccount;
            SearchWebCheck.IsChecked        = s.SearchWeb;
            IndexFileNamesCheck.IsChecked   = s.IndexFileNames;
            ShowRecentlyAddedCheck.IsChecked = s.ShowRecentlyAdded;
            RecommendedPreviewCheck.IsChecked = s.RecommendedPreview;
            PinnedPagesCheck.IsChecked       = s.PinnedPages;
            Select(RecommendedPlacementCombo, s.RecommendedPlacement.ToString());
            ResetHeightButton.IsEnabled      = s.MenuHeight > 0;

            Select(EngineCombo, s.SearchEngine.ToString());
            SearchEngineUrlBox.Text = s.SearchEngineUrl;

            bool win10 = string.Equals(s.MenuStyle, "Windows10", StringComparison.OrdinalIgnoreCase);
            Select(MenuStyleCombo,    win10 ? "Windows10" : "Windows11");
            Select(ColumnsCombo,      s.PinnedColumns.ToString());
            Select(LayoutCombo,       s.Layout.ToString());
            Select(AllAppsStyleCombo, s.AllAppsStyle.ToString());
            Select(SearchPositionCombo, s.SearchPosition.ToString());
            Select(ThemeCombo,       s.Theme.ToString());
            Select(BackdropCombo,     s.Backdrop.ToString());
            Select(StartLogoCombo,    s.StartLogo.ToString());

            UseSystemAccentCheck.IsChecked = s.UseSystemAccent;
            AccentColorBox.Text            = s.AccentColor;
            UpdateColorPreview(s.AccentColor);

            RefreshFooterList();
            RefreshWinXList();

            _layoutWas = s.Layout;
            UpdateDependentState();

            _loading = false;
        }

        // ── Footer buttons ──────────────────────────────────────────────────

        private IEnumerable<CheckBox> FooterChecks => FooterPlacesPanel.Children.OfType<StackPanel>()
                                                                        .SelectMany(row => row.Children.OfType<CheckBox>());

        /// <summary>
        /// One check box per button the footer could carry — the built-in places, then the user's
        /// own — the ones on show first, in the footer's order. A custom button also gets a way
        /// to delete it.
        /// </summary>
        private void RefreshFooterList()
        {
            var s    = _settings.Settings;
            var shown = s.FooterButtons;

            var all = FooterPlace.All.Select(p => (Key: p.Key, Label: p.Label, Custom: (CustomFooterButton?)null))
                .Concat(s.CustomFooterButtons.Select(c => (Key: c.Key, Label: c.DisplayName, Custom: (CustomFooterButton?)c)))
                .ToList();

            var ordered = shown.Select(k => all.FirstOrDefault(i => string.Equals(i.Key, k, StringComparison.OrdinalIgnoreCase)))
                               .Where(i => i.Key is not null)
                               .Concat(all.Where(i => !shown.Contains(i.Key, StringComparer.OrdinalIgnoreCase)))
                               .ToList();

            bool wasLoading = _loading;
            _loading = true;

            FooterPlacesPanel.Children.Clear();

            foreach (var item in ordered)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Width = 180, Margin = new Thickness(0, 3, 0, 3) };

                var box = new CheckBox
                {
                    Style     = (Style)FindResource("SettingsCheckBoxStyle"),
                    Content   = item.Label,
                    Tag       = item.Key,
                    IsChecked = shown.Contains(item.Key, StringComparer.OrdinalIgnoreCase),
                    MaxWidth  = item.Custom is null ? 180 : 148,
                    Margin    = new Thickness(0),
                };
                box.Checked   += (_, _) => Changed();
                box.Unchecked += (_, _) => Changed();
                row.Children.Add(box);

                if (item.Custom is { } custom)
                {
                    box.ToolTip = custom.Target;

                    var remove = new Button
                    {
                        Style   = (Style)FindResource("IconButtonStyle"),
                        Width   = 24,
                        Height  = 24,
                        Margin  = new Thickness(4, 0, 0, 0),
                        ToolTip = $"Delete {custom.DisplayName}",
                        Content = new TextBlock { Style = (Style)FindResource("GlyphStyle"), Text = "\uE711", FontSize = 10 },
                    };
                    remove.Click += (_, _) => RemoveCustom(custom);
                    row.Children.Add(remove);
                }

                FooterPlacesPanel.Children.Add(row);
            }

            _loading = wasLoading;
        }

        // ── Custom footer buttons ───────────────────────────────────────────

        private void AddCustom_Click(object sender, RoutedEventArgs e)
        {
            CustomTargetBox.Text = string.Empty;
            CustomLabelBox.Text  = string.Empty;
            ShowCustomHint(error: null);

            CustomButtonCard.ShowDetails = true;
            AddCustomButton.IsEnabled    = false;
            CustomTargetBox.Focus();
            LayoutSections();
        }

        private void CancelCustom_Click(object sender, RoutedEventArgs e) => CloseCustomEditor();

        private void CloseCustomEditor()
        {
            CustomButtonCard.ShowDetails = false;
            AddCustomButton.IsEnabled    = true;
            LayoutSections();
        }

        /// <summary>Makes the button, puts it on show at the end of the footer, and lists it with the rest.</summary>
        private void ConfirmCustom_Click(object sender, RoutedEventArgs e)
        {
            string target = CustomTargetBox.Text.Trim();
            if (target.Length == 0)
            {
                ShowCustomHint("Say what the button opens first.");
                return;
            }

            if (_typingPause.IsEnabled) { _typingPause.Stop(); Apply(); }

            var custom = new CustomFooterButton { Target = target, Label = CustomLabelBox.Text.Trim() };
            var s = _settings.Settings;
            s.CustomFooterButtons.Add(custom);
            s.FooterButtons.Add(custom.Key);

            CloseCustomEditor();
            RefreshFooterList();
            _settings.Save();

            MaintenanceStatus.Text = string.Empty;
        }

        private void RemoveCustom(CustomFooterButton custom)
        {
            if (_typingPause.IsEnabled) { _typingPause.Stop(); Apply(); }

            var s = _settings.Settings;
            s.CustomFooterButtons.Remove(custom);
            s.FooterButtons.RemoveAll(k => string.Equals(k, custom.Key, StringComparison.OrdinalIgnoreCase));

            RefreshFooterList();
            _settings.Save();
        }

        private void ShowCustomHint(string? error)
        {
            if (error is null)
            {
                CustomHint.Text = "For example C:\\Tools\\app.exe, %USERPROFILE%\\Downloads or https://example.com. " +
                                  "The name shows when you point at the button.";
                CustomHint.SetResourceReference(TextBlock.ForegroundProperty, "SubtextBrush");
            }
            else
            {
                CustomHint.Text = error;
                CustomHint.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            }
        }

        // ── Start button menu ────────────────────────────────────────────────

        /// <summary>
        /// What is in the menu, in its order, then everything else, unticked. A change is saved as
        /// it is made and the list redrawn, after the click that made it has finished.
        /// </summary>
        private void RefreshWinXList()
        {
            WinXPanel.Children.Clear();

            var items = _settings.Settings.WinXItems;

            for (int i = 0; i < items.Count; i++)
            {
                if (items[i] == WinXEntry.Divider)
                    WinXPanel.Children.Add(WinXRow(DividerLabel(), i, items.Count));
                else if (WinXEntry.Find(items[i]) is { IsAvailable: true } entry)
                    WinXPanel.Children.Add(WinXRow(WinXCheck(entry, shown: true), i, items.Count));
            }

            foreach (var entry in WinXEntry.All.Where(e => e.IsAvailable &&
                         !items.Contains(e.Key, StringComparer.OrdinalIgnoreCase)))
                WinXPanel.Children.Add(WinXRow(WinXCheck(entry, shown: false), -1, 0));
        }

        private CheckBox WinXCheck(WinXEntry entry, bool shown)
        {
            var box = new CheckBox
            {
                Style     = (Style)FindResource("SettingsCheckBoxStyle"),
                Content   = entry.Label,
                IsChecked = shown,
                Margin    = new Thickness(0),
            };

            box.Click += (_, _) => ChangeWinX(items =>
            {
                if (box.IsChecked == true) items.Add(entry.Key);
                else items.RemoveAll(k => string.Equals(k, entry.Key, StringComparison.OrdinalIgnoreCase));
            });

            return box;
        }

        private TextBlock DividerLabel() => new()
        {
            Text              = "──────  Divider",
            VerticalAlignment = VerticalAlignment.Center,
            Foreground        = (Brush)FindResource("SubtextBrush"),
        };

        /// <param name="index">Where the row is in the saved list; -1 for one that is not in it.</param>
        private Grid WinXRow(FrameworkElement content, int index, int count)
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(content);

            if (index < 0) return row;

            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            Grid.SetColumn(buttons, 1);
            row.Children.Add(buttons);

            void Move(int by) => ChangeWinX(items =>
            {
                var key = items[index];
                items.RemoveAt(index);
                items.Insert(index + by, key);
            });

            buttons.Children.Add(WinXButton("", "Move up",   index > 0,         () => Move(-1)));
            buttons.Children.Add(WinXButton("", "Move down", index < count - 1, () => Move(1)));

            if (content is TextBlock)
                buttons.Children.Add(WinXButton("", "Remove divider", true, () => ChangeWinX(items => items.RemoveAt(index))));

            return row;
        }

        private Button WinXButton(string glyph, string tip, bool enabled, Action click)
        {
            var button = new Button
            {
                Style     = (Style)FindResource("IconButtonStyle"),
                Width     = 26,
                Height    = 26,
                Margin    = new Thickness(2, 0, 0, 0),
                ToolTip   = tip,
                IsEnabled = enabled,
                Opacity   = enabled ? 1 : 0.35,
                Content   = new TextBlock { Style = (Style)FindResource("GlyphStyle"), Text = glyph, FontSize = 10 },
            };
            System.Windows.Automation.AutomationProperties.SetName(button, tip);
            button.Click += (_, _) => click();
            return button;
        }

        private void ChangeWinX(Action<List<string>> change)
        {
            change(_settings.Settings.WinXItems);
            _settings.Save();
            Dispatcher.InvokeAsync(RefreshWinXList);
        }

        private void AddWinXDivider_Click(object sender, RoutedEventArgs e) =>
            ChangeWinX(items => items.Add(WinXEntry.Divider));

        private void ResetWinX_Click(object sender, RoutedEventArgs e) => ChangeWinX(items =>
        {
            items.Clear();
            items.AddRange(WinXEntry.Defaults);
        });

        private void ResetHeight_Click(object sender, RoutedEventArgs e)
        {
            _settings.Settings.MenuHeight = 0;
            _settings.Save();
            ResetHeightButton.IsEnabled = false;
        }

        /// <summary>Every control applies itself as soon as it changes.</summary>
        private void WireChanges()
        {
            foreach (var toggle in new ToggleButton[]
                     {
                         EnableReplacementCheck, ReplaceStartButtonCheck, StartWithWindowsCheck,
                         VerboseLoggingCheck, ShowRecommendedCheck, ShowWindowsStartButtonCheck, CheckForUpdatesCheck,
                         SearchWebCheck, IndexFileNamesCheck, UseSystemAccentCheck, ShowRecentlyAddedCheck,
                         RecommendedPreviewCheck, PinnedPagesCheck, ShowAccountCheck
                     })
            {
                toggle.Checked   += (_, _) => Changed();
                toggle.Unchecked += (_, _) => Changed();
            }

            foreach (var combo in new[]
                     {
                         MenuStyleCombo, LayoutCombo, AllAppsStyleCombo, ColumnsCombo,
                         EngineCombo, ThemeCombo, BackdropCombo, SearchPositionCombo,
                         RecommendedPlacementCombo, StartLogoCombo
                     })
            {
                combo.SelectionChanged += (_, _) => Changed();
            }
        }

        private void Changed()
        {
            if (_loading) return;

            UpdateDependentState();
            Apply();
        }

        private static void Select(ComboBox combo, string tag) =>
            combo.SelectedItem = combo.Items.OfType<ComboBoxItem>()
                                     .FirstOrDefault(i => string.Equals((string)i.Tag, tag, StringComparison.OrdinalIgnoreCase))
                                 ?? combo.Items.OfType<ComboBoxItem>().FirstOrDefault();

        private static string Selected(ComboBox combo) =>
            (combo.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;

        private static T Parse<T>(ComboBox combo, T fallback) where T : struct, Enum =>
            Enum.TryParse(Selected(combo), ignoreCase: true, out T value) ? value : fallback;

        // ── What depends on what ─────────────────────────────────────────────

        /// <summary>
        /// Greys out what does not apply, and opens up what only matters once something else is
        /// chosen: where All apps opens only means something in the Standard layout, the engine
        /// only once web search is on, the address only for an engine of your own.
        /// </summary>
        private void UpdateDependentState()
        {
            bool standard = Selected(LayoutCombo) == nameof(MenuLayout.Standard);
            AllAppsStyleCard.IsEnabled  = standard;
            RecentlyAddedCard.IsEnabled = standard;
            UpdatePresetState();

            EngineCard.IsEnabled   = SearchWebCheck.IsChecked == true;
            EngineCard.ShowDetails = Selected(EngineCombo) == nameof(SearchEngine.Custom);
            UpdateSearchHint();

            AccentCard.ShowDetails = UseSystemAccentCheck.IsChecked != true;
        }

        // ── Layout preset ────────────────────────────────────────────────────

        /// <summary>The layout as last applied, so the switch into Compact can be told from staying there.</summary>
        private MenuLayout _layoutWas;

        /// <summary>
        /// Under Compact the card says whether the preset still stands, and what has moved off it,
        /// with Reset there to put it back.
        /// </summary>
        private void UpdatePresetState()
        {
            if (Selected(LayoutCombo) != nameof(MenuLayout.Compact))
            {
                LayoutCard.Description = "Compact leaves out the account and shows All apps as tiles.";
                ResetPresetButton.Visibility = Visibility.Collapsed;
                return;
            }

            var differs = LayoutPresets.CompactDifferences(_settings.Settings);

            LayoutCard.Description = differs.Count == 0
                ? "Compact preset: no account, All apps as tiles, Mica, search above the footer."
                : "Compact preset, with your own " + JoinNames(differs) + ".";
            ResetPresetButton.Visibility = differs.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private static string JoinNames(List<string> names) => names.Count switch
        {
            1 => names[0],
            2 => $"{names[0]} and {names[1]}",
            _ => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1],
        };

        private void ResetPreset_Click(object sender, RoutedEventArgs e)
        {
            if (_typingPause.IsEnabled) { _typingPause.Stop(); Apply(); }

            LayoutPresets.ApplyCompact(_settings.Settings);
            _layoutWas = MenuLayout.Compact;
            _settings.Save();
            LoadFromSettings();
        }

        private void CustomButton_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (CustomHint is not null && CustomTargetBox.Text.Trim().Length > 0) ShowCustomHint(error: null);
        }

        /// <summary>Picks a program or file; a folder or web address is simply typed in.</summary>
        private void CustomBrowse_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title  = "Choose what the button opens",
                Filter = "Programs and shortcuts (*.exe;*.lnk;*.bat;*.cmd)|*.exe;*.lnk;*.bat;*.cmd|All files (*.*)|*.*",
            };

            if (dialog.ShowDialog(this) != true) return;

            CustomTargetBox.Text = dialog.FileName;
            if (string.IsNullOrWhiteSpace(CustomLabelBox.Text))
                CustomLabelBox.Text = System.IO.Path.GetFileNameWithoutExtension(dialog.FileName);
        }

        private void SearchEngineUrlBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateSearchHint();
            Typed();
        }

        /// <summary>
        /// Says so when a custom address will not work: the box is free text, and the alternative
        /// to telling the user here is a web result that silently searches somewhere else.
        /// </summary>
        private void UpdateSearchHint()
        {
            if (SearchEngineUrlHint is null) return;

            if (string.IsNullOrWhiteSpace(SearchEngineUrlBox.Text))
            {
                SearchEngineUrlHint.Text = "Paste a search address and put {q} where the term goes " +
                                           "— for example https://lite.duckduckgo.com/lite/?q={q}";
                SearchEngineUrlHint.SetResourceReference(TextBlock.ForegroundProperty, "SubtextBrush");
                return;
            }

            if (SearchEngines.IsUsableCustom(SearchEngineUrlBox.Text))
            {
                SearchEngineUrlHint.Text = "Searches will open " +
                                           SearchEngines.UrlFor(SearchEngine.Custom, SearchEngineUrlBox.Text, "example");
                SearchEngineUrlHint.SetResourceReference(TextBlock.ForegroundProperty, "SubtextBrush");
                return;
            }

            SearchEngineUrlHint.Text = "That is not a web address. It has to start with http:// or " +
                                       "https:// — until it does, searches use " +
                                       SearchEngines.DisplayName(SearchEngines.Default) + ".";
            SearchEngineUrlHint.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        }

        // ── Accent ───────────────────────────────────────────────────────────

        private void AccentColorBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateColorPreview(AccentColorBox.Text);
            Typed();
        }

        private void UpdateColorPreview(string hex)
        {
            if (ColorPreview is null) return;

            var color = ThemeService.ParseColor(hex);
            if (color is null) return;

            ColorPreview.Fill = new SolidColorBrush(color.Value);
        }

        private void ColorPreset_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: string hex }) return;

            AccentColorBox.Text = hex;
            _typingPause.Stop();
            Apply();
        }

        // ── Maintenance ──────────────────────────────────────────────────────

        private async void RefreshIndex_Click(object sender, RoutedEventArgs e)
        {
            MaintenanceStatus.Text = "Rebuilding…";
            IconService.Clear();
            await _app.AppIndex.RefreshAsync();
            MaintenanceStatus.Text = $"Found {_app.AppIndex.Apps.Count} apps.";
        }

        private void ResetPins_Click(object sender, RoutedEventArgs e)
        {
            var answer = MessageBox.Show(this,
                "Clear your pinned apps and groups and start again from the defaults?",
                "NewStart", MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (answer != MessageBoxResult.Yes) return;

            _settings.Settings.PinnedGroups.Clear();
            _settings.Settings.PinnedApps.Clear();
            _settings.Save();

            MaintenanceStatus.Text = "Pinned apps reset. They rebuild the next time the menu opens.";
        }

        // ── Profiles ─────────────────────────────────────────────────────────

        /// <summary>Any change may move the settings off the active profile, or back onto it.</summary>
        private void OnSettingsSaved(object? sender, EventArgs e) => Dispatcher.InvokeAsync(RefreshProfiles);

        /// <summary>A restore, or a profile switched to from here or from the tray: everything on the page is stale.</summary>
        private void OnSettingsReplaced(object? sender, EventArgs e) => Dispatcher.InvokeAsync(() =>
        {
            _typingPause.Stop();
            LoadFromSettings();
            RefreshProfiles();
        });

        /// <summary>
        /// Lists the profiles, with the active one chosen, and says whether the settings have moved
        /// on from it. Without an active profile the list shows a "none" entry, so choosing any
        /// real one is a change of selection.
        /// </summary>
        private void RefreshProfiles()
        {
            var    profiles = _settings.ListProfiles();
            string? active  = profiles.FirstOrDefault(n =>
                string.Equals(n, _settings.Settings.ActiveProfile, StringComparison.OrdinalIgnoreCase));
            bool   matches  = active is not null && _settings.MatchesProfile(active);

            bool wasLoading = _loading;
            _loading = true;

            ProfileCombo.Items.Clear();
            if (active is null)
                ProfileCombo.Items.Add(new ComboBoxItem { Tag = string.Empty, Content = profiles.Count == 0 ? "No profiles yet" : "No profile" });
            foreach (var name in profiles)
                ProfileCombo.Items.Add(new ComboBoxItem { Tag = name, Content = name });
            Select(ProfileCombo, active ?? string.Empty);

            _loading = wasLoading;

            ProfileCombo.IsEnabled          = profiles.Count > 0;
            UpdateProfileButton.Visibility  = active is not null && !matches ? Visibility.Visible : Visibility.Collapsed;
            DeleteProfileButton.Visibility  = active is not null ? Visibility.Visible : Visibility.Collapsed;

            ProfileCard.Description = active is null
                ? "Save everything on this page, and your pins, as a profile to switch back to later."
                : matches
                    ? $"Using {active}. Pick another profile to switch to it."
                    : $"Using {active}, changed since it was saved.";
        }

        private void ProfileCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading) return;

            string name = Selected(ProfileCombo);
            if (name.Length == 0 ||
                string.Equals(name, _settings.Settings.ActiveProfile, StringComparison.OrdinalIgnoreCase)) return;

            if (_typingPause.IsEnabled) { _typingPause.Stop(); Apply(); }

            // Switching replaces the pins too, so say so when what is here now is not kept anywhere.
            if (!_settings.ListProfiles().Any(_settings.MatchesProfile))
            {
                var answer = MessageBox.Show(this,
                    $"Your current settings and pins are not saved in a profile. Switch to {name} anyway?",
                    "NewStart", MessageBoxButton.YesNo, MessageBoxImage.Question);

                if (answer != MessageBoxResult.Yes)
                {
                    Dispatcher.InvokeAsync(RefreshProfiles);
                    return;
                }
            }

            if (_settings.SwitchToProfile(name, out string error)) ShowProfileStatus($"Switched to {name}.");
            else
            {
                ShowProfileStatus(error);
                Dispatcher.InvokeAsync(RefreshProfiles);
            }
        }

        private void UpdateProfile_Click(object sender, RoutedEventArgs e)
        {
            if (_settings.Settings.ActiveProfile is not { } name) return;
            SaveProfile(name);
        }

        private void NewProfile_Click(object sender, RoutedEventArgs e)
        {
            ProfileNameBox.Text         = string.Empty;
            ProfileNamePanel.Visibility = Visibility.Visible;
            NewProfileButton.IsEnabled  = false;
            ShowProfileStatus(null);
            ProfileNameBox.Focus();
            LayoutSections();
        }

        private void CancelProfile_Click(object sender, RoutedEventArgs e) => CloseProfileEditor();

        private void CloseProfileEditor()
        {
            ProfileNamePanel.Visibility = Visibility.Collapsed;
            NewProfileButton.IsEnabled  = true;
            LayoutSections();
        }

        private void ProfileNameBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)       { ConfirmProfile_Click(sender, e); e.Handled = true; }
            else if (e.Key == Key.Escape) { CloseProfileEditor();            e.Handled = true; }
        }

        private void ConfirmProfile_Click(object sender, RoutedEventArgs e)
        {
            if (SettingsService.CleanProfileName(ProfileNameBox.Text, out string error) is not { } name)
            {
                ShowProfileStatus(error);
                return;
            }

            if (_settings.ListProfiles().Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                var answer = MessageBox.Show(this,
                    $"There is already a profile called {name}. Replace it with the current settings and pins?",
                    "NewStart", MessageBoxButton.YesNo, MessageBoxImage.Question);

                if (answer != MessageBoxResult.Yes) return;
            }

            if (SaveProfile(name)) CloseProfileEditor();
        }

        private bool SaveProfile(string name)
        {
            if (_typingPause.IsEnabled) { _typingPause.Stop(); Apply(); }

            if (!_settings.SaveProfile(name, out string error))
            {
                ShowProfileStatus(error);
                return false;
            }

            ShowProfileStatus($"Saved {_settings.Settings.ActiveProfile}.");
            RefreshProfiles();
            return true;
        }

        private void DeleteProfile_Click(object sender, RoutedEventArgs e)
        {
            if (_settings.Settings.ActiveProfile is not { } name) return;

            var answer = MessageBox.Show(this,
                $"Delete the profile {name}? Your current settings and pins stay as they are.",
                "NewStart", MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (answer != MessageBoxResult.Yes) return;

            if (_settings.DeleteProfile(name, out string error)) ShowProfileStatus($"Deleted {name}.");
            else                                                 ShowProfileStatus(error);

            RefreshProfiles();
        }

        private void ShowProfileStatus(string? text)
        {
            ProfileStatus.Text       = text ?? string.Empty;
            ProfileStatus.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        // ── Backup ───────────────────────────────────────────────────────────

        private void ExportSettings_Click(object sender, RoutedEventArgs e)
        {
            // Whatever is still waiting on a pause in typing belongs in the backup too.
            if (_typingPause.IsEnabled) { _typingPause.Stop(); Apply(); }

            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title      = "Back up NewStart",
                FileName   = $"NewStart backup {DateTime.Now:yyyy-MM-dd}.json",
                DefaultExt = ".json",
                Filter     = "NewStart backup (*.json)|*.json",
            };

            if (dialog.ShowDialog(this) != true) return;

            try
            {
                _settings.Export(dialog.FileName);
                MaintenanceStatus.Text = $"Backed up to {dialog.FileName}.";
            }
            catch (Exception ex)
            {
                MaintenanceStatus.Text = $"Could not back up: {ex.Message}";
            }
        }

        private void ImportSettings_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title  = "Restore NewStart from a backup",
                Filter = "NewStart backup (*.json)|*.json|All files (*.*)|*.*",
            };

            if (dialog.ShowDialog(this) != true) return;

            if (!Services.SettingsService.TryLoadBackup(dialog.FileName, out var backup, out string error))
            {
                MaintenanceStatus.Text = error;
                return;
            }

            // A footer button opens whatever it names in one click, so a backup from somewhere
            // else gets to say what it would add before it is trusted with that.
            var known = new HashSet<string>(
                _settings.Settings.CustomFooterButtons.Select(c => c.Target.Trim()), StringComparer.OrdinalIgnoreCase);
            var added = backup.CustomFooterButtons
                .Select(c => c.Target.Trim())
                .Where(t => !known.Contains(t))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            string question = "Replace your current settings and pinned apps with the ones in this backup?";
            if (added.Count > 0)
                question += "\n\nIt adds footer buttons that open:\n" +
                            string.Join("\n", added.Take(10).Select(t => "  • " + t)) +
                            (added.Count > 10 ? $"\n  …and {added.Count - 10} more" : string.Empty) +
                            "\n\nOnly restore a backup you made yourself or trust.";

            var answer = MessageBox.Show(this, question, "NewStart", MessageBoxButton.YesNo,
                                         added.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Question);

            if (answer != MessageBoxResult.Yes) return;

            _typingPause.Stop();
            _settings.Import(backup, dialog.FileName);

            LoadFromSettings();
            MaintenanceStatus.Text = "Restored. Your pins come back the next time the menu opens.";
        }

        // ── Apply ────────────────────────────────────────────────────────────

        /// <summary>Applies typed text once the typing pauses.</summary>
        private void Typed()
        {
            if (_loading) return;

            _typingPause.Stop();
            _typingPause.Start();
        }

        private void Apply()
        {
            if (_loading) return;

            var s = _settings.Settings;
            bool startWithWindowsWas = s.StartWithWindows;

            s.EnableReplacement  = EnableReplacementCheck.IsChecked  == true;
            s.ReplaceStartButton = ReplaceStartButtonCheck.IsChecked == true;
            s.Hotkey             = _hotkey.IsUsable ? _hotkey.ToString() : string.Empty;
            s.VerboseLogging     = VerboseLoggingCheck.IsChecked     == true;
            s.StartWithWindows   = StartWithWindowsCheck.IsChecked   == true;
            s.CheckForUpdates    = CheckForUpdatesCheck.IsChecked    == true;
            s.ShowRecommended    = ShowRecommendedCheck.IsChecked    == true;
            s.ShowWindowsStartButton = ShowWindowsStartButtonCheck.IsChecked == true;
            s.ShowAccount        = ShowAccountCheck.IsChecked        == true;
            // The footer's own order stands — it is set by dragging there — with anything newly
            // ticked joining at the end and anything unticked dropping out.
            var ticked = FooterChecks.Where(b => b.IsChecked == true).Select(b => (string)b.Tag).ToList();
            var order  = s.FooterButtons.Where(k => ticked.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList();
            order.AddRange(ticked.Where(k => !order.Contains(k, StringComparer.OrdinalIgnoreCase)));
            s.FooterButtons = order;
            s.SearchWeb          = SearchWebCheck.IsChecked          == true;
            s.IndexFileNames     = IndexFileNamesCheck.IsChecked     == true;
            s.ShowRecentlyAdded  = ShowRecentlyAddedCheck.IsChecked  == true;
            s.RecommendedPreview = RecommendedPreviewCheck.IsChecked == true;
            s.PinnedPages        = PinnedPagesCheck.IsChecked        == true;
            s.RecommendedPlacement = Parse(RecommendedPlacementCombo, RecommendedPlacement.Below);

            s.SearchEngine = Parse(EngineCombo, SearchEngines.Default);

            // Kept whatever it says, so switching engines and back does not lose it, but an address
            // that cannot produce a search is not allowed to become the chosen engine: that would
            // turn the web result into a click that does nothing.
            s.SearchEngineUrl = SearchEngineUrlBox.Text.Trim();

            if (s.SearchEngine == SearchEngine.Custom && !SearchEngines.IsUsableCustom(s.SearchEngineUrl))
                s.SearchEngine = SearchEngines.Default;

            string styleWas = s.MenuStyle;
            s.MenuStyle    = Selected(MenuStyleCombo) == "Windows10" ? "Windows10" : "Windows11";

            // The taskbar's icons follow the menu to the side it opens from — only when Position
            // itself is changed here, so a taskbar the user aligned some other way is left alone.
            if (!string.Equals(styleWas, s.MenuStyle, StringComparison.OrdinalIgnoreCase))
                TaskbarAlignment.Set(left: s.MenuStyle == "Windows10");
            s.Layout       = Parse(LayoutCombo, MenuLayout.Compact);
            s.AllAppsStyle = Parse(AllAppsStyleCombo, AllAppsMode.Flyout);
            s.SearchPosition = Parse(SearchPositionCombo, SearchPosition.Top);

            if (int.TryParse(Selected(ColumnsCombo), out int columns)) s.PinnedColumns = columns;

            s.Theme    = Parse(ThemeCombo, ThemeMode.System);
            s.Backdrop = Parse(BackdropCombo, BackdropMode.Acrylic);
            s.StartLogo = Parse(StartLogoCombo, StartLogoStyle.Windows);

            s.UseSystemAccent = UseSystemAccentCheck.IsChecked == true;

            var accent = AccentColorBox.Text.Trim();
            if (ThemeService.ParseColor(accent) is not null) s.AccentColor = accent;

            // Picking Compact brings its preset with it. Only on the switch itself: from then on
            // every setting it chose is the user's to change.
            bool presetApplied = s.Layout == MenuLayout.Compact && _layoutWas != MenuLayout.Compact;
            if (presetApplied) LayoutPresets.ApplyCompact(s);
            _layoutWas = s.Layout;

            _settings.Save();   // raises Changed, which re-applies theme and hooks

            if (presetApplied) LoadFromSettings();
            else               UpdatePresetState();

            if (s.StartWithWindows != startWithWindowsWas)
                _settings.ApplyStartWithWindows(s.StartWithWindows);
        }

        // ── Hotkey capture ───────────────────────────────────────────────────

        private void ShowHotkey()
        {
            HotkeyBox.Text = _hotkey.IsSet ? _hotkey.ToString() : HotkeyPrompt;
            HotkeyClearButton.IsEnabled = _hotkey.IsSet;
        }

        private void Hotkey_GotFocus(object sender, KeyboardFocusChangedEventArgs e) =>
            HotkeyBox.Text = "Press a shortcut…";

        private void Hotkey_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => ShowHotkey();

        private void Hotkey_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            e.Handled = true;

            // Tab has to keep moving focus or the box becomes a trap for keyboard users.
            if (e.Key == Key.Tab)
            {
                e.Handled = false;
                return;
            }

            var key = e.Key == Key.System ? e.SystemKey : e.Key;

            if (key == Key.Escape)
            {
                Keyboard.ClearFocus();
                ShowHotkey();
                return;
            }

            // Modifiers alone are the user still assembling the combination, not the combination.
            if (Hotkey.IsModifier(key))
            {
                HotkeyBox.Text = DescribeModifiers(Keyboard.Modifiers) + "…";
                return;
            }

            var candidate = new Hotkey(Keyboard.Modifiers, key);

            if (!candidate.IsUsable)
            {
                HotkeyCard.Description = $"{candidate} needs a modifier — hold Ctrl, Alt, Shift or Win as well.";
                return;
            }

            _hotkey        = candidate;
            HotkeyBox.Text = candidate.ToString();
            HotkeyClearButton.IsEnabled = true;
            HotkeyCard.Description = $"{candidate} now opens the built-in Start menu.";
            Apply();
        }

        private static string DescribeModifiers(ModifierKeys modifiers)
        {
            var parts = new List<string>(4);

            if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
            if (modifiers.HasFlag(ModifierKeys.Alt))     parts.Add("Alt");
            if (modifiers.HasFlag(ModifierKeys.Shift))   parts.Add("Shift");
            if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");

            return parts.Count == 0 ? string.Empty : string.Join("+", parts) + "+";
        }

        private void HotkeyClear_Click(object sender, RoutedEventArgs e)
        {
            _hotkey = Hotkey.None;
            ShowHotkey();
            HotkeyCard.Description = "Shortcut cleared.";
            Apply();
        }
    }
}
