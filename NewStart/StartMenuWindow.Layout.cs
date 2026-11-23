using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NewStart.Controls;
using NewStart.Interop;
using NewStart.Models;
using NewStart.Services;

namespace NewStart
{
    /// <summary>
    /// The shape of the pinned view: a height the menu can be dragged to, pins that turn a page at
    /// a time, and where Recommended sits — scrolling with the pins, held under them, or beside them.
    /// </summary>
    public partial class StartMenuWindow
    {
        // ── Recommended placement ────────────────────────────────────────────

        /// <summary>How wide Recommended's own column is, beside the pins.</summary>
        private const double SideColumnDip = 300;

        private bool RecommendedBeside =>
            Settings.ShowRecommended && Settings.RecommendedPlacement == RecommendedPlacement.Side;

        /// <summary>
        /// Moves Recommended to where it belongs: its own column; under pins that turn in pages,
        /// where it stays put while they turn; or at the end of the pins, scrolling with them.
        /// </summary>
        private void ApplyRecommendedPlacement()
        {
            bool beside = RecommendedBeside;

            Panel host = beside           ? RecommendedSideHost
                       : Settings.PinnedPages ? RecommendedBelowHost
                       : PinnedContent;

            if (!ReferenceEquals(RecommendedSection.Parent, host))
            {
                (RecommendedSection.Parent as Panel)?.Children.Remove(RecommendedSection);
                host.Children.Add(RecommendedSection);
            }

            RecommendedSideColumn.Visibility = beside ? Visibility.Visible : Visibility.Collapsed;
            Resources["RecommendedColumns"]  = beside ? 1 : 2;
        }

        // ── Dragging the height ──────────────────────────────────────────────

        private bool _resizing;
        private int  _resizeStartY;
        private int  _resizeStartPx;

        /// <summary>The grip goes on the edge away from the taskbar, which is the edge that moves.</summary>
        private void PlaceResizeGrip() =>
            ResizeGrip.VerticalAlignment = _taskbarOnTop ? VerticalAlignment.Bottom : VerticalAlignment.Top;

        private void ResizeGrip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_view != View.Pinned || _transitioning) return;
            e.Handled = true;

            if (e.ClickCount == 2)
            {
                EndResize(save: false);
                Settings.MenuHeight = 0;
                _settingsService.SaveDeferred();
                FitHeightToContent();
                return;
            }

            if (!NativeMethods.GetCursorPos(out var at)) return;

            StopFrameAnimation();
            FolderPopup.IsOpen = false;

            _resizing      = true;
            _resizeStartY  = at.Y;
            _resizeStartPx = _heightPx;
            ResizeGrip.CaptureMouse();
        }

        private void ResizeGrip_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_resizing || !NativeMethods.GetCursorPos(out var at)) return;

            // In physical pixels throughout, so the edge stays under the pointer at any scale.
            int    moved   = _taskbarOnTop ? at.Y - _resizeStartY : _resizeStartY - at.Y;
            double tallest = Math.Max(FloorHeightDip, (_workHeightPx - _gapPx) / _scale);

            SetHeight(Math.Clamp((_resizeStartPx + moved) / _scale, FloorHeightDip, tallest));
        }

        private void ResizeGrip_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => EndResize(save: true);

        private void ResizeGrip_LostMouseCapture(object sender, MouseEventArgs e) => EndResize(save: true);

        private void EndResize(bool save)
        {
            if (!_resizing) return;
            _resizing = false;

            if (ResizeGrip.IsMouseCaptured) ResizeGrip.ReleaseMouseCapture();
            if (!save) return;

            Settings.MenuHeight = Math.Round(_heightDip);
            _settingsService.SaveDeferred();
            LogService.Debug($"Menu height dragged to {Settings.MenuHeight:0}.");
        }

        // ── Pinned pages ─────────────────────────────────────────────────────

        /// <summary>Where each page of pins starts, from the top of the pins; the first is always 0.</summary>
        private readonly List<double> _pageStarts = new() { 0 };

        private int  _pinnedPage;
        private bool _pageAnimating;
        private long _lastTurnAt;
        private int  _wheelDelta;
        private bool _repaginateQueued;
        private EventHandler? _pageTick;

        /// <summary>
        /// Room added under the last page, so it too can be scrolled up to the top; left out of the
        /// height the pins are said to need.
        /// </summary>
        private double _lastPagePadDip;

        private const double PageTurnMs = 260;

        private bool PagesOn => Settings.PinnedPages;

        private void ApplyPinnedPaging()
        {
            bool on = PagesOn;

            // Hidden, not disabled: the pins still scroll, only by page and from here.
            PinnedScroll.VerticalScrollBarVisibility = on ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;
            PinnedScroll.PanningMode                 = on ? PanningMode.None : PanningMode.VerticalOnly;

            if (on)
            {
                ScheduleRepaginate();
                return;
            }

            StopPageAnimation();
            _pageStarts.Clear();
            _pageStarts.Add(0);
            _pinnedPage          = 0;
            PinnedContent.Clip   = null;
            SetLastPagePad(0);
            UpdatePinnedPager();
        }

        /// <summary>Back to the first page, as the menu opens.</summary>
        private void ResetPinnedPage()
        {
            if (!PagesOn) return;

            Repaginate();
            ShowPinnedPage(0, animate: false);
        }

        private void ScheduleRepaginate()
        {
            if (_repaginateQueued) return;
            _repaginateQueued = true;

            Dispatcher.InvokeAsync(() =>
            {
                _repaginateQueued = false;
                Repaginate();
            }, DispatcherPriority.Loaded);
        }

        /// <summary>
        /// Splits the pins into pages that each fill the space they have, breaking only between
        /// rows, so no page shows half a tile. A group's heading stays with its first row.
        /// </summary>
        private void Repaginate()
        {
            if (!PagesOn) return;

            double viewport = PinnedScroll.ViewportHeight;
            if (viewport <= 0 || !GroupsPanel.IsVisible) return;

            var blocks = PageBlocks();

            _pageStarts.Clear();
            _pageStarts.Add(0);

            double start = 0;
            while (_pageStarts.Count < 100)
            {
                // The first thing that does not fit on this page starts the next one.
                double next = double.PositiveInfinity;
                foreach (var (top, bottom) in blocks)
                    if (bottom > start + viewport + 0.5 && top > start + 0.5 && top < next) next = top;

                if (double.IsPositiveInfinity(next)) break;

                _pageStarts.Add(next);
                start = next;
            }

            SetLastPagePad(_pageStarts.Count > 1
                ? Math.Max(0, Math.Ceiling(_pageStarts[^1] + viewport - GroupsPanel.ActualHeight))
                : 0);

            _pinnedPage = Math.Clamp(_pinnedPage, 0, _pageStarts.Count - 1);
            if (!_pageAnimating) ShowPinnedPage(_pinnedPage, animate: false);
            else UpdatePinnedPager();
        }

        /// <summary>Each row of tiles as a span from the top of the pins, its group's heading included in its first.</summary>
        private List<(double Top, double Bottom)> PageBlocks()
        {
            var blocks = new List<(double, double)>();

            foreach (var child in GroupsPanel.Children)
            {
                if (child is not FrameworkElement container || !container.IsVisible) continue;

                var box  = BoundsIn(container, GroupsPanel);
                var grid = FindDescendant<TileGrid>(container);

                if (grid is null || grid.Children.Count == 0)
                {
                    blocks.Add((box.Top, box.Bottom));
                    continue;
                }

                var gridBox = BoundsIn(grid, GroupsPanel);

                foreach (var item in grid.Children)
                {
                    if (item is not FrameworkElement tile || !tile.IsVisible) continue;

                    var r = BoundsIn(tile, GroupsPanel);
                    blocks.Add((r.Top - gridBox.Top < 1 ? box.Top : r.Top, r.Bottom));
                }
            }

            return blocks;
        }

        private static T? FindDescendant<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T found) return found;
                if (FindDescendant<T>(child) is { } deeper) return deeper;
            }

            return null;
        }

        private void SetLastPagePad(double pad)
        {
            if (Math.Abs(pad - _lastPagePadDip) < 0.5) return;

            _lastPagePadDip       = pad;
            PinnedContent.Margin  = new Thickness(0, 0, 0, pad);
        }

        /// <summary>The page the pins are on, or the one they were last scrolled into.</summary>
        private int CurrentPinnedPage()
        {
            double offset = PinnedScroll.VerticalOffset + 1;
            int page = 0;
            for (int i = 1; i < _pageStarts.Count; i++)
                if (_pageStarts[i] <= offset) page = i;
            return page;
        }

        private void TurnPinnedPage(int page)
        {
            if (page < 0 || page >= _pageStarts.Count || page == CurrentPinnedPage() && !_pageAnimating) return;

            _lastTurnAt = Environment.TickCount64;
            ShowPinnedPage(page, animate: true);
        }

        private void ShowPinnedPage(int page, bool animate)
        {
            page        = Math.Clamp(page, 0, _pageStarts.Count - 1);
            _pinnedPage = page;
            UpdatePinnedPager();

            double from = PinnedScroll.VerticalOffset;
            double to   = _pageStarts[page];

            if (!animate || Math.Abs(to - from) < 1)
            {
                StopPageAnimation();
                PinnedScroll.ScrollToVerticalOffset(to);
                ClipToPages(to, to);
                return;
            }

            // Both pages show through the turn; only the one turned to once it is done.
            ClipToPages(from, to);

            StopPageAnimation();
            _pageAnimating = true;

            var clock = Stopwatch.StartNew();
            _pageTick = (_, _) =>
            {
                double t = Math.Min(1, clock.Elapsed.TotalMilliseconds / PageTurnMs);
                PinnedScroll.ScrollToVerticalOffset(from + (to - from) * EaseOut(t));

                if (t < 1) return;

                StopPageAnimation();
                ClipToPages(to, to);
            };
            CompositionTarget.Rendering += _pageTick;
        }

        private void StopPageAnimation()
        {
            if (_pageTick is not null) CompositionTarget.Rendering -= _pageTick;
            _pageTick      = null;
            _pageAnimating = false;
        }

        /// <summary>
        /// Hides whatever of the next page peeks in under this one: the space a page has is rarely
        /// a whole number of rows.
        /// </summary>
        private void ClipToPages(double a, double b)
        {
            if (!PagesOn || _pageStarts.Count < 2)
            {
                PinnedContent.Clip = null;
                return;
            }

            double top    = Math.Min(a, b);
            double bottom = Math.Max(PageEnd(a), PageEnd(b));

            // Generous at the sides, where tiles grow a little when pointed at.
            PinnedContent.Clip = new RectangleGeometry(new Rect(-40, top, PinnedContent.ActualWidth + 80, bottom - top));
        }

        private double PageEnd(double start)
        {
            foreach (double next in _pageStarts)
                if (next > start + 0.5) return next;
            return GroupsPanel.ActualHeight + _lastPagePadDip + 40;
        }

        private void UpdatePinnedPager()
        {
            int pages = PagesOn ? _pageStarts.Count : 1;

            if (pages < 2)
            {
                PinnedPager.Visibility = Visibility.Collapsed;
                PinnedPager.Children.Clear();
                return;
            }

            PinnedPager.Visibility = Visibility.Visible;

            if (PinnedPager.Children.Count != pages)
            {
                PinnedPager.Children.Clear();

                for (int i = 0; i < pages; i++)
                {
                    int page = i;
                    var dot  = new Button
                    {
                        Style     = (Style)FindResource("FlatButtonStyle"),
                        Padding   = new Thickness(4, 3, 4, 3),
                        Focusable = false,
                        ToolTip   = $"Page {i + 1}",
                        Content   = new Border { Width = 6, CornerRadius = new CornerRadius(3) },
                    };
                    AutomationProperties.SetName(dot, $"Pinned page {i + 1}");
                    dot.Click += (_, _) => TurnPinnedPage(page);
                    PinnedPager.Children.Add(dot);
                }
            }

            for (int i = 0; i < pages; i++)
            {
                if (PinnedPager.Children[i] is not Button { Content: Border mark }) continue;

                bool current = i == _pinnedPage;
                mark.Height = current ? 16 : 6;
                mark.SetResourceReference(Border.BackgroundProperty, current ? "AccentBrush" : "SubtextBrush");
            }
        }

        private void PinnedScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (!PagesOn || _pageStarts.Count < 2) return;
            e.Handled = true;

            // A touchpad sends many small turns for one swipe; a mouse sends one of 120.
            _wheelDelta += e.Delta;
            if (Math.Abs(_wheelDelta) < 120) return;

            int step = _wheelDelta < 0 ? 1 : -1;
            _wheelDelta = 0;

            if (Environment.TickCount64 - _lastTurnAt < PageTurnMs) return;
            TurnPinnedPage(CurrentPinnedPage() + step);
        }

        private void PinnedScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (!PagesOn) return;

            if (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0)
            {
                ScheduleRepaginate();
                return;
            }

            if (_pageAnimating || e.VerticalChange == 0) return;

            // Moved by something else, such as the keyboard bringing a tile into view: follow it,
            // and show everything in view unless it landed on a page exactly.
            _pinnedPage = CurrentPinnedPage();
            if (Math.Abs(PinnedScroll.VerticalOffset - _pageStarts[_pinnedPage]) < 1)
                ClipToPages(_pageStarts[_pinnedPage], _pageStarts[_pinnedPage]);
            else
                PinnedContent.Clip = null;

            UpdatePinnedPager();
        }

        /// <summary>
        /// A tile held near the top or bottom edge during a drag turns the page that way, as the
        /// pins would otherwise have scrolled.
        /// </summary>
        private bool AutoTurnPage(double y)
        {
            if (!PagesOn || _pageStarts.Count < 2) return false;
            if (_pageAnimating || Environment.TickCount64 - _lastTurnAt < 700) return true;

            if (y < AutoScrollZone)
                TurnPinnedPage(CurrentPinnedPage() - 1);
            else if (y > PinnedScroll.ActualHeight - AutoScrollZone)
                TurnPinnedPage(CurrentPinnedPage() + 1);

            return true;
        }
    }
}
