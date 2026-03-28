using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using StartMenuHost.Interop;
using StartMenuHost.Models;
using StartMenuHost.Services;

namespace StartMenuHost
{
    public partial class StartMenuWindow : Window
    {
        // ── Services ─────────────────────────────────────────────────────────
        private readonly AppDiscoveryService _discovery = new();

        // ── Data ─────────────────────────────────────────────────────────────
        private List<AppEntry> _allApps = new();
        private readonly ObservableCollection<SearchResultItem> _searchResults = new();

        // ── Search state ──────────────────────────────────────────────────────
        private readonly WindowsSearchService _windowsSearch = new();
        private CancellationTokenSource? _searchCts;
        private DispatcherTimer? _searchDebounce;

        // ── Tab state ────────────────────────────────────────────────────────
        private enum Tab { Pinned, AllApps }
        private Tab _activeTab = Tab.Pinned;

        // ── Drag-reorder state ───────────────────────────────────────────────
        private Button? _draggedTile;
        private Point   _dragStartPoint;

        // ── Group panels (rebuilt each call to RebuildPinnedView) ─────────────
        private readonly List<(WrapPanel Wrap, PinnedGroup Data)> _groupPanels = new();

        // ── Animation state ──────────────────────────────────────────────────
        private bool _animating;

        // ─────────────────────────────────────────────────────────────────────
        public StartMenuWindow()
        {
            InitializeComponent();
            SearchResultsList.ItemsSource = _searchResults;

            _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            _searchDebounce.Tick += SearchDebounce_Tick;

            Loaded += (_, _) =>
            {
                EnableBlur();
                LoadApps();
            };
        }

        // ── Positioning ──────────────────────────────────────────────────────
        public void PositionWindow()
        {
            var area     = SystemParameters.WorkArea;
            var settings = ((App)Application.Current).SettingsService.Settings;

            Left = settings.MenuStyle == "Windows11"
                ? (area.Width  - Width)  / 2
                : 0;
            Top = area.Height - Height;
        }

        // ── DWM blur / acrylic ───────────────────────────────────────────────
        private void EnableBlur()
        {
            var hwnd = new WindowInteropHelper(this).EnsureHandle();

            var bb = new NativeMethods.DWM_BLURBEHIND
            {
                dwFlags  = NativeMethods.DWM_BB_ENABLE,
                fEnable  = true,
                hRgnBlur = IntPtr.Zero
            };
            NativeMethods.DwmEnableBlurBehindWindow(hwnd, ref bb);

            int dark = 1;
            NativeMethods.DwmSetWindowAttribute(
                hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE,
                ref dark, sizeof(int));

            int backdrop = 3; // Windows 11 Acrylic
            NativeMethods.DwmSetWindowAttribute(
                hwnd, NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE,
                ref backdrop, sizeof(int));
        }

        // ── Data loading ─────────────────────────────────────────────────────
        private void LoadApps()
        {
            Task.Run(() => _discovery.GetAllApps())
                .ContinueWith(t =>
                {
                    _allApps = t.Result;

                    // All-apps view: alphabetically grouped ICollectionView
                    var view = CollectionViewSource.GetDefaultView(_allApps);
                    view.GroupDescriptions.Clear();
                    view.GroupDescriptions.Add(
                        new PropertyGroupDescription(nameof(AppEntry.FirstLetter)));
                    view.SortDescriptions.Clear();
                    view.SortDescriptions.Add(
                        new SortDescription(nameof(AppEntry.Name), ListSortDirection.Ascending));
                    AllAppsView.ItemsSource = view;

                    RebuildPinnedView();

                }, System.Threading.CancellationToken.None,
                   TaskContinuationOptions.OnlyOnRanToCompletion,
                   TaskScheduler.FromCurrentSynchronizationContext());
        }

        // ── Pinned view ───────────────────────────────────────────────────────
        private void RebuildPinnedView()
        {
            GroupsPanel.Children.Clear();
            _groupPanels.Clear();

            var settings = ((App)Application.Current).SettingsService.Settings;

            // One-time migration from legacy flat PinnedApps list
            if (settings.PinnedGroups.Count == 0)
            {
                var group = new PinnedGroup { Name = string.Empty, Order = 0 };
                group.Apps = settings.PinnedApps.Count > 0
                    ? settings.PinnedApps.OrderBy(p => p.Order).ToList()
                    : _allApps.Take(21)
                              .Select((a, i) => new PinnedApp { Name = a.Name, Path = a.Path, Order = i })
                              .ToList();
                settings.PinnedGroups.Add(group);
                ((App)Application.Current).SettingsService.Save();
            }

            foreach (var group in settings.PinnedGroups.OrderBy(g => g.Order))
                GroupsPanel.Children.Add(BuildGroupContainer(group));
        }

        private FrameworkElement BuildGroupContainer(PinnedGroup group)
        {
            var settings  = ((App)Application.Current).SettingsService.Settings;
            bool multiGroup = settings.PinnedGroups.Count > 1;
            var container = new StackPanel { Margin = new Thickness(0, 0, 0, multiGroup ? 12 : 4) };

            // ── Header ───────────────────────────────────────────────────────
            var headerGrid = new Grid { Margin = new Thickness(4, 4, 4, 2) };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameBox = new TextBox
            {
                Text                     = group.Name,
                FontSize                 = 11,
                FontWeight               = FontWeights.SemiBold,
                Foreground               = (Brush)FindResource("SubtextBrush"),
                Background               = Brushes.Transparent,
                BorderThickness          = new Thickness(0, 0, 0, 1),
                BorderBrush              = Brushes.Transparent,
                Padding                  = new Thickness(0),
                MinWidth                 = 60,
                Tag                      = group,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            nameBox.GotFocus  += GroupNameBox_GotFocus;
            nameBox.LostFocus += GroupNameBox_LostFocus;
            nameBox.KeyDown   += GroupNameBox_KeyDown;
            Grid.SetColumn(nameBox, 0);
            headerGrid.Children.Add(nameBox);

            var sep = new Border
            {
                Height            = 1,
                Background        = (Brush)FindResource("SeparatorBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin            = new Thickness(8, 0, 8, 0)
            };
            Grid.SetColumn(sep, 1);
            headerGrid.Children.Add(sep);

            var delBtn = new Button
            {
                Style   = (Style)FindResource("FlatButtonStyle"),
                ToolTip = "Remove group",
                Tag     = group,
                Width   = 22,
                Height  = 22,
                Content = new TextBlock
                {
                    FontFamily = new FontFamily("Segoe MDL2 Assets"),
                    Text       = "\uE711",
                    FontSize   = 10,
                    Foreground = (Brush)FindResource("SubtextBrush")
                }
            };
            delBtn.Click += DeleteGroup_Click;
            Grid.SetColumn(delBtn, 2);
            headerGrid.Children.Add(delBtn);

            // Header visible only when there are multiple groups
            headerGrid.Visibility = multiGroup ? Visibility.Visible : Visibility.Collapsed;
            container.Children.Add(headerGrid);

            // ── Tiles WrapPanel ───────────────────────────────────────────────
            var wrap = new WrapPanel
            {
                ItemWidth  = 88,
                ItemHeight = 88,
                Margin     = new Thickness(4, 2, 4, 4),
                MinHeight  = 96,   // always a drop target even when empty
                AllowDrop  = true
            };
            wrap.DragOver += PinnedPanel_DragOver;
            wrap.Drop     += (s, e) => GroupWrap_Drop(s, e, wrap);

            foreach (var pinnedApp in group.Apps.OrderBy(a => a.Order))
            {
                var appEntry = _allApps.FirstOrDefault(
                    a => string.Equals(a.Path, pinnedApp.Path, StringComparison.OrdinalIgnoreCase));
                if (appEntry is not null)
                    wrap.Children.Add(BuildAppTile(appEntry));
            }

            container.Children.Add(wrap);
            _groupPanels.Add((wrap, group));

            return container;
        }

        // ── Group management ──────────────────────────────────────────────────
        private void NewGroup_Click(object sender, RoutedEventArgs e)
        {
            var settings = ((App)Application.Current).SettingsService.Settings;
            settings.PinnedGroups.Add(new PinnedGroup
            {
                Name  = string.Empty,
                Order = settings.PinnedGroups.Count
            });
            ((App)Application.Current).SettingsService.Save();
            RebuildPinnedView();
        }

        private void DeleteGroup_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.Tag is not PinnedGroup group) return;

            var settings = ((App)Application.Current).SettingsService.Settings;
            if (settings.PinnedGroups.Count <= 1) return; // keep at least one group

            // Move apps to first remaining group
            var target = settings.PinnedGroups
                .Where(g => g != group)
                .OrderBy(g => g.Order)
                .First();
            int nextOrder = target.Apps.Count;
            foreach (var app in group.Apps)
            {
                app.Order = nextOrder++;
                target.Apps.Add(app);
            }

            settings.PinnedGroups.Remove(group);

            // Re-index group orders
            var sorted = settings.PinnedGroups.OrderBy(g => g.Order).ToList();
            for (int i = 0; i < sorted.Count; i++) sorted[i].Order = i;

            ((App)Application.Current).SettingsService.Save();
            RebuildPinnedView();
        }

        private void GroupNameBox_GotFocus(object sender, RoutedEventArgs e)
        {
            if (sender is TextBox tb)
                tb.BorderBrush = (Brush)FindResource("AccentBrush");
        }

        private void GroupNameBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (sender is TextBox tb && tb.Tag is PinnedGroup group)
            {
                tb.BorderBrush = Brushes.Transparent;
                group.Name     = tb.Text.Trim();
                ((App)Application.Current).SettingsService.Save();
            }
        }

        private void GroupNameBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (sender is not TextBox tb) return;
            if (e.Key == Key.Enter)
                tb.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            else if (e.Key == Key.Escape)
                Keyboard.ClearFocus();
        }

        // ── App tile builder ──────────────────────────────────────────────────
        private Button BuildAppTile(AppEntry app)
        {
            var iconBorder = new Border
            {
                Width        = 42, Height   = 42,
                CornerRadius = new CornerRadius(8),
                Background   = new SolidColorBrush(Color.FromRgb(0x2E, 0x2E, 0x2E)),
                Margin       = new Thickness(0, 0, 0, 4),
                HorizontalAlignment = HorizontalAlignment.Center
            };

            if (app.Icon is not null)
            {
                var img = new Image { Source = app.Icon, Width = 34, Height = 34 };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                iconBorder.Child = img;
            }

            var label = new TextBlock
            {
                Text        = app.Name.Length > 13 ? app.Name[..12] + "…" : app.Name,
                FontSize    = 10,
                Foreground  = (Brush)FindResource("ForegroundBrush"),
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            stack.Children.Add(iconBorder);
            stack.Children.Add(label);

            var btn = new Button
            {
                Style     = (Style)FindResource("AppTileStyle"),
                Content   = stack,
                ToolTip   = app.Name,
                Tag       = app.Path,
                AllowDrop = true
            };

            btn.Click += (_, _) => LaunchPath(app.Path);
            btn.PreviewMouseLeftButtonDown += TileDrag_Start;
            btn.PreviewMouseMove           += TileDrag_Move;
            btn.ContextMenu = BuildTileContextMenu(btn, app.Path);

            return btn;
        }

        // ── Animations ───────────────────────────────────────────────────────
        public void AnimateOpen()
        {
            SearchBox.Text = string.Empty;
            RestoreActiveTab();

            Opacity = 0;
            MenuScaleTransform.ScaleX    = 0.97;
            MenuScaleTransform.ScaleY    = 0.97;
            MenuTranslateTransform.Y     = 14;

            var ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
            var dur  = TimeSpan.FromMilliseconds(220);

            BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
            MenuScaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty,
                new DoubleAnimation(0.97, 1, dur) { EasingFunction = ease });
            MenuScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty,
                new DoubleAnimation(0.97, 1, dur) { EasingFunction = ease });
            MenuTranslateTransform.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(14, 0, dur) { EasingFunction = ease });

            Dispatcher.BeginInvoke(() => SearchBox.Focus(),
                System.Windows.Threading.DispatcherPriority.Input);
        }

        public void AnimateClose()
        {
            if (_animating) return;
            _animating = true;

            var ease = new QuarticEase { EasingMode = EasingMode.EaseIn };
            var dur  = TimeSpan.FromMilliseconds(140);

            var opAnim = new DoubleAnimation(Opacity, 0, dur) { EasingFunction = ease };
            opAnim.Completed += (_, _) => { Hide(); _animating = false; };

            BeginAnimation(OpacityProperty, opAnim);
            MenuScaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty,
                new DoubleAnimation(1, 0.97, dur) { EasingFunction = ease });
            MenuTranslateTransform.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(0, 10, dur) { EasingFunction = ease });
        }

        // ── Tab switching ────────────────────────────────────────────────────
        private void Tab_Checked(object sender, RoutedEventArgs e)
        {
            _activeTab = sender == AllAppsTab ? Tab.AllApps : Tab.Pinned;
            if (!IsLoaded || !string.IsNullOrWhiteSpace(SearchBox?.Text)) return;
            ShowTabContent(_activeTab);
        }

        private void RestoreActiveTab()
        {
            if (_activeTab == Tab.AllApps) AllAppsTab.IsChecked = true;
            else                           PinnedTab.IsChecked  = true;
            ShowTabContent(_activeTab);
        }

        private void ShowTabContent(Tab tab)
        {
            SearchView.Visibility = Visibility.Collapsed;

            var incoming = tab == Tab.Pinned ? (FrameworkElement)PinnedView : AllAppsView;
            var outgoing = tab == Tab.Pinned ? (FrameworkElement)AllAppsView : PinnedView;

            outgoing.Visibility = Visibility.Collapsed;

            if (incoming.Visibility == Visibility.Visible) return;
            incoming.Opacity    = 0;
            incoming.Visibility = Visibility.Visible;
            incoming.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(110))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }

        private void ShowSearchContent()
        {
            PinnedView.Visibility  = Visibility.Collapsed;
            AllAppsView.Visibility = Visibility.Collapsed;

            if (SearchView.Visibility == Visibility.Visible) return;
            SearchView.Opacity    = 0;
            SearchView.Visibility = Visibility.Visible;
            SearchView.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(110))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }

        // ── Search ───────────────────────────────────────────────────────────
        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            var q = SearchBox.Text;
            SearchPlaceholder.Visibility = string.IsNullOrEmpty(q)
                ? Visibility.Visible : Visibility.Collapsed;

            if (string.IsNullOrWhiteSpace(q))
            {
                _searchDebounce!.Stop();
                _searchCts?.Cancel();
                ShowTabContent(_activeTab);
                return;
            }

            ShowSearchContent();
            SearchCountText.Text = "Searching\u2026";
            _searchDebounce!.Stop();
            _searchDebounce.Start();
        }

        private async void SearchDebounce_Tick(object? sender, EventArgs e)
        {
            _searchDebounce!.Stop();

            _searchCts?.Cancel();
            _searchCts = new CancellationTokenSource();
            var ct = _searchCts.Token;

            var q = SearchBox.Text;
            if (string.IsNullOrWhiteSpace(q)) return;

            try
            {
                var results = await _windowsSearch.SearchAsync(q, ct);
                if (ct.IsCancellationRequested) return;

                _searchResults.Clear();
                foreach (var r in results) _searchResults.Add(r);

                SearchCountText.Text = results.Count == 0 ? "No results" : "Best match";
                if (results.Count > 0) SearchResultsList.SelectedIndex = 0;
            }
            catch (OperationCanceledException) { }
        }

        private void SearchBox_KeyDown(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Escape:
                    AnimateClose();
                    break;
                case Key.Enter:
                    if (SearchResultsList.SelectedItem is SearchResultItem sel)
                        LaunchPath(sel.Path);
                    else if (_searchResults.FirstOrDefault() is SearchResultItem first)
                        LaunchPath(first.Path);
                    break;
                case Key.Down:
                    if (SearchResultsList.Items.Count > 0)
                    {
                        SearchResultsList.Focus();
                        if (SearchResultsList.SelectedIndex < 0)
                            SearchResultsList.SelectedIndex = 0;
                    }
                    break;
            }
        }

        private void SearchResultsList_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                if (SearchResultsList.SelectedItem is SearchResultItem app)
                    LaunchPath(app.Path);
                e.Handled = true;
            }
            else if (e.Key == Key.Up && SearchResultsList.SelectedIndex == 0)
            {
                // Navigate back up into the search box
                SearchBox.Focus();
                SearchBox.CaretIndex = SearchBox.Text.Length;
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                AnimateClose();
                e.Handled = true;
            }
        }

        // ── Drag-to-reorder pinned tiles ─────────────────────────────────────
        private void TileDrag_Start(object sender, MouseButtonEventArgs e)
        {
            _dragStartPoint = e.GetPosition(null);
            _draggedTile    = sender as Button;
        }

        private void TileDrag_Move(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || _draggedTile == null) return;

            var diff = e.GetPosition(null) - _dragStartPoint;
            if (Math.Abs(diff.X) <= SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(diff.Y) <= SystemParameters.MinimumVerticalDragDistance) return;

            var tile = _draggedTile;
            _draggedTile = null;

            tile.Opacity = 0.45;
            DragDrop.DoDragDrop(tile, new DataObject("PinnedTile", tile), DragDropEffects.Move);
            tile.Opacity = 1.0;
        }

        private void PinnedPanel_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent("PinnedTile")
                ? DragDropEffects.Move
                : DragDropEffects.None;
            e.Handled = true;
        }

        private void GroupWrap_Drop(object sender, DragEventArgs e, WrapPanel targetWrap)
        {
            if (!e.Data.GetDataPresent("PinnedTile")) return;

            var src      = (Button)e.Data.GetData("PinnedTile");
            var srcPanel = _groupPanels.FirstOrDefault(p => p.Wrap.Children.Contains(src));
            if (srcPanel.Wrap == null) return;

            int srcIdx  = srcPanel.Wrap.Children.IndexOf(src);
            int dropIdx = HitTestTileIndex(e.GetPosition(targetWrap), targetWrap);

            if (ReferenceEquals(srcPanel.Wrap, targetWrap) && srcIdx == dropIdx) return;

            srcPanel.Wrap.Children.Remove(src);

            int insertAt;
            if (ReferenceEquals(srcPanel.Wrap, targetWrap))
                insertAt = srcIdx < dropIdx
                    ? Math.Min(dropIdx - 1, targetWrap.Children.Count)
                    : Math.Min(dropIdx,     targetWrap.Children.Count);
            else
                insertAt = Math.Min(dropIdx, targetWrap.Children.Count);

            targetWrap.Children.Insert(insertAt, src);
            SaveGroups();
        }

        private int HitTestTileIndex(Point panelPos, WrapPanel panel)
        {
            for (int i = 0; i < panel.Children.Count; i++)
            {
                var child  = (UIElement)panel.Children[i];
                var origin = child.TransformToAncestor(panel).Transform(new Point(0, 0));
                if (new Rect(origin.X, origin.Y, 88, 88).Contains(panelPos))
                    return i;
            }
            return panel.Children.Count;
        }

        private void SaveGroups()
        {
            for (int g = 0; g < _groupPanels.Count; g++)
            {
                var (wrap, data) = _groupPanels[g];
                data.Order = g;
                data.Apps.Clear();

                for (int i = 0; i < wrap.Children.Count; i++)
                {
                    if (wrap.Children[i] is Button btn && btn.Tag is string path)
                    {
                        data.Apps.Add(new PinnedApp
                        {
                            Name  = btn.ToolTip?.ToString() ?? string.Empty,
                            Path  = path,
                            Order = i
                        });
                    }
                }
            }

            ((App)Application.Current).SettingsService.Save();
        }

        // ── Context menus ─────────────────────────────────────────────────────
        private ContextMenu BuildTileContextMenu(Button tile, string appPath)
        {
            var menu = new ContextMenu();

            var open = new MenuItem { Header = "Open" };
            open.Click += (_, _) => LaunchPath(appPath);

            var unpin = new MenuItem { Header = "Unpin from Start" };
            unpin.Click += (_, _) => UnpinTile(tile);

            var location = new MenuItem { Header = "Open file location" };
            location.Click += (_, _) => OpenFileLocation(appPath);

            menu.Items.Add(open);
            menu.Items.Add(new Separator());
            menu.Items.Add(unpin);
            menu.Items.Add(location);
            return menu;
        }

        private void UnpinTile(Button tile)
        {
            var panel = _groupPanels.FirstOrDefault(p => p.Wrap.Children.Contains(tile));
            if (panel.Wrap == null) return;
            panel.Wrap.Children.Remove(tile);
            SaveGroups();
        }

        private void PinApp(AppEntry app)
        {
            if (_groupPanels.Count == 0) return;

            // Don't pin if already pinned anywhere
            if (_groupPanels.Any(gp => gp.Data.Apps.Any(
                    a => string.Equals(a.Path, app.Path, StringComparison.OrdinalIgnoreCase))))
                return;

            _groupPanels[0].Wrap.Children.Add(BuildAppTile(app));
            SaveGroups();
        }

        private void OpenFileLocation(string path)
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }); }
            catch { }
        }

        // ── List interactions ────────────────────────────────────────────────
        private void AppList_Launch(object sender, MouseButtonEventArgs e)
        {
            var path = ((ListView)sender).SelectedItem switch
            {
                AppEntry         app => app.Path,
                SearchResultItem r   => r.Path,
                _                    => null
            };
            if (path is not null) LaunchPath(path);
        }

        private void AppList_RightClick(object sender, MouseButtonEventArgs e)
        {
            // Walk visual tree to find the ListViewItem that was right-clicked
            var obj = e.OriginalSource as DependencyObject;
            while (obj != null && obj is not ListViewItem)
                obj = VisualTreeHelper.GetParent(obj);

            if (obj is not ListViewItem lvi) return;
            lvi.IsSelected = true;

            string?   appPath;
            AppEntry? appEntry;

            switch (lvi.DataContext)
            {
                case AppEntry app:
                    appPath  = app.Path;
                    appEntry = app;
                    break;
                case SearchResultItem r:
                    appPath  = r.Path;
                    appEntry = _allApps.FirstOrDefault(
                        a => string.Equals(a.Path, r.Path, StringComparison.OrdinalIgnoreCase))
                        ?? new AppEntry { Name = r.Name, Path = r.Path, Icon = r.Icon };
                    break;
                default:
                    return;
            }

            var menu = new ContextMenu { PlacementTarget = lvi, Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse };

            var open = new MenuItem { Header = "Open" };
            open.Click += (_, _) => LaunchPath(appPath!);

            var pin = new MenuItem { Header = "Pin to Start" };
            pin.Click += (_, _) => PinApp(appEntry!);

            var location = new MenuItem { Header = "Open file location" };
            location.Click += (_, _) => OpenFileLocation(appPath!);

            menu.Items.Add(open);
            menu.Items.Add(new Separator());
            menu.Items.Add(pin);
            menu.Items.Add(location);
            menu.IsOpen = true;
            e.Handled = true;
        }

        // ── Bottom bar ───────────────────────────────────────────────────────
        private void FileExplorer_Click(object sender, RoutedEventArgs e)
        {
            Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
            AnimateClose();
        }

        private void Terminal_Click(object sender, RoutedEventArgs e)
        {
            try   { Process.Start(new ProcessStartInfo("wt.exe")  { UseShellExecute = true }); }
            catch { Process.Start(new ProcessStartInfo("cmd.exe") { UseShellExecute = true }); }
            AnimateClose();
        }

        private void Settings_Click(object sender, RoutedEventArgs e)
        {
            Process.Start(new ProcessStartInfo("ms-settings:") { UseShellExecute = true });
            AnimateClose();
        }

        private void PowerButton_Click(object sender, RoutedEventArgs e)
            => PowerPopup.IsOpen = !PowerPopup.IsOpen;

        private void Sleep_Click(object sender, RoutedEventArgs e)
        {
            PowerPopup.IsOpen = false; AnimateClose();
            Process.Start(new ProcessStartInfo(
                "rundll32.exe", "powrprof.dll,SetSuspendState 0,1,0")
                { UseShellExecute = true });
        }

        private void Shutdown_Click(object sender, RoutedEventArgs e)
        {
            PowerPopup.IsOpen = false; AnimateClose();
            NativeMethods.AcquireShutdownPrivilege();
            NativeMethods.ExitWindowsEx(NativeMethods.EWX_SHUTDOWN,
                NativeMethods.SHTDN_REASON_MAJOR_OTHER | NativeMethods.SHTDN_REASON_FLAG_PLANNED);
        }

        private void Restart_Click(object sender, RoutedEventArgs e)
        {
            PowerPopup.IsOpen = false; AnimateClose();
            NativeMethods.AcquireShutdownPrivilege();
            NativeMethods.ExitWindowsEx(NativeMethods.EWX_REBOOT,
                NativeMethods.SHTDN_REASON_MAJOR_OTHER | NativeMethods.SHTDN_REASON_FLAG_PLANNED);
        }

        // ── Launch helper ────────────────────────────────────────────────────
        private void LaunchPath(string path)
        {
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                AnimateClose();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not launch:\n{ex.Message}", "Start Menu Host",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}
