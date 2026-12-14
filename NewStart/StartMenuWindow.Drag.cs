using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NewStart.Models;
using NewStart.Services;

namespace NewStart
{
    /// <summary>
    /// Dragging tiles about: in the pinned grid, between its groups, onto one another to make a
    /// folder, and inside an open folder.
    /// <para>
    /// The arrangement changes while the tile is still in the hand, not when it is let go. The
    /// tile being dragged leaves a faint slot where it would land, a lifted copy of it follows the
    /// pointer, and the tiles around the slot glide aside as it moves — so what the grid will look
    /// like is on screen the whole time. Letting go only settles it.
    /// </para>
    /// <para>
    /// Done by hand with mouse capture rather than through OLE drag and drop, which runs a modal
    /// loop of its own and shows nothing of the drop until it has happened.
    /// </para>
    /// </summary>
    public partial class StartMenuWindow
    {
        /// <summary>How long the tiles take to glide out of the way.</summary>
        private const double GlideMs = 190;

        /// <summary>How close to the top or bottom of the pinned list the pointer scrolls it.</summary>
        private const double AutoScrollZone = 28;

        private sealed class TileDrag
        {
            public required Button      Tile;
            public required FrameworkElement Surface;   // holds the capture; the ghost is drawn over it
            public required bool        InFolder;
            public required Point       Grab;      // where on the tile it was picked up
            public required DragGhost   Ghost;
            public required AdornerLayer Layer;
            public Button?              Merge;
        }

        private TileDrag? _drag;

        /// <summary>
        /// How long the pointer has to stay on a tile's edge before the grid makes room there.
        /// <para>
        /// Reordering the moment the pointer touched an edge made folders impossible to create:
        /// on the way to a tile's middle the pointer always crosses its edge first, the tile
        /// glided aside at once, and its middle was never there to be reached. Waiting a moment
        /// lets the pointer pass over the edge, as on Windows.
        /// </para>
        /// </summary>
        private const double ReorderDwellMs = 220;

        private DispatcherTimer?             _reorderDwell;
        private (Panel Wrap, int Index)?     _pendingReorder;

        private void RequestReorder(Panel wrap, int index)
        {
            if (_pendingReorder is { } pending && ReferenceEquals(pending.Wrap, wrap) && pending.Index == index) return;

            _pendingReorder = (wrap, index);

            if (_reorderDwell is null)
            {
                _reorderDwell = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(ReorderDwellMs) };
                _reorderDwell.Tick += (_, _) =>
                {
                    _reorderDwell.Stop();
                    LogService.Try("Making room for a dragged tile", ApplyPendingReorder);
                };
            }

            _reorderDwell.Stop();
            _reorderDwell.Start();
        }

        private void CancelReorder()
        {
            _reorderDwell?.Stop();
            _pendingReorder = null;
        }

        private void ApplyPendingReorder()
        {
            _reorderDwell?.Stop();
            if (_pendingReorder is not { } pending || _drag is null) return;

            _pendingReorder = null;
            MoveDraggedTile(pending.Wrap, pending.Index);
        }

        private void Tile_MouseDown(object sender, MouseButtonEventArgs e)
        {
            _dragOrigin  = e.GetPosition(this);

            // A live folder's items are the folder's, and stay in the order the folder puts them.
            _draggedTile = sender is Button { Tag: PinnedLink { InMirror: true } } ? null : sender as Button;
        }

        private void Tile_MouseMove(object sender, MouseEventArgs e)
        {
            if (_drag is not null || _draggedTile is null || e.LeftButton != MouseButtonState.Pressed) return;

            var delta = e.GetPosition(this) - _dragOrigin;
            if (Math.Abs(delta.X) <= SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) <= SystemParameters.MinimumVerticalDragDistance) return;

            var tile = _draggedTile;
            _draggedTile = null;

            LogService.Try($"Dragging {Describe(tile)}", () => BeginTileDrag(tile, e));
        }

        // ── Start ────────────────────────────────────────────────────────────

        private void BeginTileDrag(Button tile, MouseEventArgs e)
        {
            bool inFolder = FolderItems.Children.Contains(tile);

            FrameworkElement surface = inFolder ? FolderPanel : RootBorder;
            var layer = AdornerLayer.GetAdornerLayer(surface);
            if (layer is null) return;

            // A drag on the grid puts an open folder away; one inside the folder keeps it open.
            if (!inFolder) FolderPopup.IsOpen = false;

            // Capturing the mouse can cost the menu activation for a moment; that must not read as
            // the user leaving Start with a tile in their hand.
            _deactivateGuard++;

            var ghost = new DragGhost(surface, Snapshot(tile), tile.RenderSize);
            layer.Add(ghost);

            _drag = new TileDrag
            {
                Tile     = tile,
                Surface  = surface,
                InFolder = inFolder,
                Grab     = e.GetPosition(tile),
                Ghost    = ghost,
                Layer    = layer,
            };

            // The tile stays in the grid as the slot it will land in.
            tile.Opacity = 0.18;

            // Captured before listening for its loss: taking the capture takes it from the tile,
            // which held it since the press, and that loss bubbles up through the surface too.
            Mouse.Capture(surface, CaptureMode.Element);

            surface.MouseMove           += DragSurface_MouseMove;
            surface.MouseLeftButtonUp   += DragSurface_MouseUp;
            surface.LostMouseCapture    += DragSurface_LostCapture;

            UpdateTileDrag(e.GetPosition(surface));
        }

        /// <summary>A picture of the tile as it looks now, hover and all, for the copy in the hand.</summary>
        private static BitmapSource Snapshot(FrameworkElement tile)
        {
            var dpi    = VisualTreeHelper.GetDpi(tile);
            int width  = Math.Max(1, (int)Math.Ceiling(tile.ActualWidth  * dpi.DpiScaleX));
            int height = Math.Max(1, (int)Math.Ceiling(tile.ActualHeight * dpi.DpiScaleY));

            // Drawn through a brush rather than rendered directly: a bitmap rendered from an element
            // inside a panel carries the element's offset in that panel, and comes out shifted or
            // empty.
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
                dc.DrawRectangle(new VisualBrush(tile), null, new Rect(0, 0, tile.ActualWidth, tile.ActualHeight));

            var bitmap = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return bitmap;
        }

        // ── Move ─────────────────────────────────────────────────────────────

        private void DragSurface_MouseMove(object sender, MouseEventArgs e)
        {
            if (_drag is null) return;
            LogService.Try("Moving a dragged tile", () => UpdateTileDrag(e.GetPosition(_drag.Surface)));
        }

        private void UpdateTileDrag(Point at)
        {
            var drag = _drag!;
            drag.Ghost.MoveTo(new Point(at.X - drag.Grab.X, at.Y - drag.Grab.Y));

            if (!drag.InFolder) AutoScroll(at);

            // Which panel is under the pointer: the folder's own, or one of the groups.
            Panel?  wrap = null;
            Border?    zone = null;

            if (drag.InFolder)
            {
                wrap = FolderItems;
            }
            else
            {
                foreach (var panel in _groupPanels)
                {
                    if (!BoundsIn(panel.Zone, drag.Surface).Contains(at)) continue;
                    wrap = panel.Wrap;
                    zone = panel.Zone;
                    break;
                }
            }

            if (wrap is null)
            {
                SetMerge(null);
                CancelReorder();
                return;
            }

            if (zone is not null) ShowDropFeedback(zone, drag.Merge);

            var local = drag.Surface.TranslatePoint(at, wrap);
            int index = TileIndexAt(local, wrap, out double localX);

            if (index < 0)
            {
                SetMerge(null);

                // Past the last tile, or into an empty group: to the end of it. The gaps between
                // tiles land here too, so on the grid it waits like any edge, or crossing a gap on
                // the way to a tile would throw the dragged one to the end of the group.
                bool alreadyLast = wrap.Children.Count > 0 && ReferenceEquals(wrap.Children[^1], drag.Tile);
                if (wrap.Children.Count == 0)
                {
                    CancelReorder();
                    MoveDraggedTile(wrap, 0);
                }
                else if (!alreadyLast && BoundsIn(wrap, drag.Surface).Contains(at) && IsPastLastTile(local, wrap))
                {
                    if (drag.InFolder) MoveDraggedTile(wrap, wrap.Children.Count);
                    else               RequestReorder(wrap, wrap.Children.Count);
                }
                else
                {
                    CancelReorder();
                }
                return;
            }

            if (wrap.Children[index] is not Button hovered || ReferenceEquals(hovered, drag.Tile))
            {
                SetMerge(null);
                CancelReorder();
                return;
            }

            // On the grid, the middle of another tile makes a folder; only its edges make room.
            bool canMerge = !drag.InFolder && MergeTarget(local, wrap, drag.Tile) is not null;
            if (canMerge)
            {
                CancelReorder();
                SetMerge(hovered);
                return;
            }

            SetMerge(null);

            // Inside a folder nothing merges, so there is no middle to wait for.
            if (drag.InFolder) MoveDraggedTile(wrap, index);
            else               RequestReorder(wrap, index);
        }

        /// <summary>Below the last row, or level with it and beyond its last tile — not a gap mid-row.</summary>
        private static bool IsPastLastTile(Point local, Panel wrap)
        {
            var last   = (UIElement)wrap.Children[^1];
            var bounds = new Rect(last.TranslatePoint(new Point(0, 0), wrap), last.RenderSize);

            return local.Y > bounds.Bottom || (local.Y >= bounds.Top && local.X > bounds.Right);
        }

        /// <summary>Puts the dragged tile's slot at <paramref name="index"/> of <paramref name="wrap"/>, gliding the rest aside.</summary>
        private void MoveDraggedTile(Panel wrap, int index)
        {
            var drag   = _drag!;
            var origin = drag.Tile.Parent as Panel;
            if (origin is null) return;

            if (ReferenceEquals(origin, wrap) && origin.Children.IndexOf(drag.Tile) == index) return;

            var panels = ReferenceEquals(origin, wrap) ? new[] { wrap } : new[] { origin, wrap };

            Glide(drag.Surface, drag.Tile, panels, () =>
            {
                origin.Children.Remove(drag.Tile);
                wrap.Children.Insert(Math.Clamp(index, 0, wrap.Children.Count), drag.Tile);
                if (!drag.InFolder) UpdateEmptyStates();
            });
        }

        /// <summary>
        /// Makes a change to the panels' contents and animates every tile from where it was to
        /// where the change put it, instead of letting it jump. Positions are taken as drawn, so a
        /// tile still gliding from the last change carries on from where it actually is.
        /// </summary>
        private static void Glide(FrameworkElement surface, UIElement still, IReadOnlyList<Panel> panels, Action change)
        {
            var before = new Dictionary<UIElement, Point>();
            foreach (var panel in panels)
                foreach (UIElement child in panel.Children)
                    before[child] = child.TranslatePoint(new Point(0, 0), surface);

            change();

            foreach (var panel in panels)
                foreach (UIElement child in panel.Children)
                {
                    if (child.RenderTransform is not TranslateTransform shift || shift.IsFrozen)
                        child.RenderTransform = shift = new TranslateTransform();

                    shift.BeginAnimation(TranslateTransform.XProperty, null);
                    shift.BeginAnimation(TranslateTransform.YProperty, null);
                    shift.X = shift.Y = 0;
                }

            surface.UpdateLayout();

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var span = TimeSpan.FromMilliseconds(GlideMs);

            foreach (var panel in panels)
                foreach (UIElement child in panel.Children)
                {
                    if (ReferenceEquals(child, still) || !before.TryGetValue(child, out var was)) continue;

                    var now = child.TranslatePoint(new Point(0, 0), surface);
                    double dx = was.X - now.X, dy = was.Y - now.Y;
                    if (Math.Abs(dx) < 0.5 && Math.Abs(dy) < 0.5) continue;

                    var shift = (TranslateTransform)child.RenderTransform;
                    shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(dx, 0, span) { EasingFunction = ease });
                    shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(dy, 0, span) { EasingFunction = ease });
                }
        }

        private void SetMerge(Button? target)
        {
            var drag = _drag!;
            if (ReferenceEquals(drag.Merge, target)) return;

            drag.Merge?.ClearValue(BackgroundProperty);
            drag.Merge = target;
            drag.Merge?.SetValue(BackgroundProperty, FindResource("AccentSubtleBrush"));

            // The copy in the hand shrinks a little over a tile it would go into, as it does on Windows.
            drag.Ghost.SetMerging(target is not null);
        }

        private void AutoScroll(Point at)
        {
            var inScroll = _drag!.Surface.TranslatePoint(at, PinnedScroll);

            if (inScroll.X < 0 || inScroll.X > PinnedScroll.ActualWidth) return;

            if (AutoTurnPage(inScroll.Y)) return;

            if (inScroll.Y < AutoScrollZone)
                PinnedScroll.ScrollToVerticalOffset(PinnedScroll.VerticalOffset - 10);
            else if (inScroll.Y > PinnedScroll.ActualHeight - AutoScrollZone)
                PinnedScroll.ScrollToVerticalOffset(PinnedScroll.VerticalOffset + 10);
        }

        private static Rect BoundsIn(FrameworkElement element, Visual ancestor) =>
            element.IsVisible
                ? element.TransformToAncestor(ancestor).TransformBounds(new Rect(element.RenderSize))
                : Rect.Empty;

        // ── Finish ───────────────────────────────────────────────────────────

        private void DragSurface_MouseUp(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            EndTileDrag();
        }

        /// <summary>
        /// Capture taken away mid-drag — another window, a system dialog — settles it where it is.
        /// Only the surface's own loss counts: LostMouseCapture bubbles, and a tile inside giving
        /// up a capture it held is no reason to end anything. Every drag once ended the moment it
        /// began on exactly that.
        /// </summary>
        private void DragSurface_LostCapture(object sender, MouseEventArgs e)
        {
            if (_drag is null || !ReferenceEquals(e.OriginalSource, _drag.Surface)) return;
            EndTileDrag();
        }

        private void EndTileDrag()
        {
            var drag = _drag;
            if (drag is null) return;

            // Let go on an edge before the grid made room: the drop still lands there.
            if (drag.Merge is null) LogService.Try("Making room for a dropped tile", ApplyPendingReorder);
            CancelReorder();

            _drag = null;

            drag.Surface.MouseMove         -= DragSurface_MouseMove;
            drag.Surface.MouseLeftButtonUp -= DragSurface_MouseUp;
            drag.Surface.LostMouseCapture  -= DragSurface_LostCapture;
            if (Mouse.Captured is not null) Mouse.Capture(null);

            drag.Layer.Remove(drag.Ghost);
            drag.Tile.Opacity = 1.0;

            var merge = drag.Merge;
            merge?.ClearValue(BackgroundProperty);
            ClearDropFeedback();

            LogService.Try($"Dropping {Describe(drag.Tile)}", () =>
            {
                if (drag.InFolder)
                {
                    CommitFolderOrder();
                }
                else if (merge is not null)
                {
                    LogService.Debug($"Merging {Describe(drag.Tile)} into {Describe(merge)}");
                    MergeTiles(drag.Tile, merge);
                }
                else
                {
                    UpdateEmptyStates();
                    SaveGroups();
                }
            });

            ReleaseDeactivationGuard(dismissIfFocusLost: false);
        }

        /// <summary>The folder's apps in the order its tiles now stand, written back and shown on its tile.</summary>
        private void CommitFolderOrder()
        {
            if (_openFolderTile?.Tag is not AppFolder folder) return;

            var order = FolderItems.Children.OfType<Button>().Select(b => b.Tag).OfType<AppEntry>().ToList();
            if (order.Count != folder.Apps.Count || order.SequenceEqual(folder.Apps)) return;

            folder.Apps.Clear();
            foreach (var app in order) folder.Apps.Add(app);

            RefreshFolderTile(_openFolderTile);
            SaveGroups();
        }

        // ── Footer ───────────────────────────────────────────────────────────

        /// <summary>
        /// The footer's places and custom buttons are dragged into a new order the same way tiles
        /// are, live, along the row. The Windows Start button and Power keep their ends.
        /// </summary>
        private sealed class FooterDrag
        {
            public required Button       Button;
            public required Point        Grab;
            public required DragGhost    Ghost;
            public required AdornerLayer Layer;
        }

        private FooterDrag? _footerDrag;
        private Button?     _footerPressed;
        private Point       _footerPressAt;

        private void AttachFooterDrag(Button button)
        {
            button.PreviewMouseLeftButtonDown += (_, e) =>
            {
                _footerPressed = button;
                _footerPressAt = e.GetPosition(this);
            };
            button.PreviewMouseLeftButtonUp += (_, _) => _footerPressed = null;
            button.PreviewMouseMove         += FooterButton_MouseMove;
        }

        private static bool IsMovableFooterButton(object element) =>
            element is Button { Tag: FooterPlace or CustomFooterButton };

        private void FooterButton_MouseMove(object sender, MouseEventArgs e)
        {
            if (_footerDrag is not null || _footerPressed is null || e.LeftButton != MouseButtonState.Pressed) return;

            var delta = e.GetPosition(this) - _footerPressAt;
            if (Math.Abs(delta.X) <= SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) <= SystemParameters.MinimumVerticalDragDistance) return;

            var button = _footerPressed;
            _footerPressed = null;

            LogService.Try("Dragging a footer button", () => BeginFooterDrag(button, e));
        }

        private void BeginFooterDrag(Button button, MouseEventArgs e)
        {
            var layer = AdornerLayer.GetAdornerLayer(RootBorder);
            if (layer is null) return;

            ClosePowerTray();
            _deactivateGuard++;

            var ghost = new DragGhost(RootBorder, Snapshot(button), new Size(button.ActualWidth, button.ActualHeight));
            layer.Add(ghost);

            _footerDrag = new FooterDrag { Button = button, Grab = e.GetPosition(button), Ghost = ghost, Layer = layer };
            button.Opacity = 0.18;

            Mouse.Capture(RootBorder, CaptureMode.Element);
            RootBorder.MouseMove         += FooterSurface_MouseMove;
            RootBorder.MouseLeftButtonUp += FooterSurface_MouseUp;
            RootBorder.LostMouseCapture  += FooterSurface_LostCapture;

            UpdateFooterDrag(e.GetPosition(RootBorder));
        }

        private void FooterSurface_MouseMove(object sender, MouseEventArgs e)
        {
            if (_footerDrag is null) return;
            LogService.Try("Moving a footer button", () => UpdateFooterDrag(e.GetPosition(RootBorder)));
        }

        /// <summary>Only across: whichever button the pointer is level with, however far above or below.</summary>
        private void UpdateFooterDrag(Point at)
        {
            var drag = _footerDrag!;
            drag.Ghost.MoveTo(new Point(at.X - drag.Grab.X, at.Y - drag.Grab.Y));

            double x = RootBorder.TranslatePoint(at, FooterIcons).X;

            for (int i = 0; i < FooterIcons.Children.Count; i++)
            {
                if (FooterIcons.Children[i] is not FrameworkElement child) continue;

                double left = child.TranslatePoint(new Point(0, 0), FooterIcons).X;
                if (x < left || x >= left + child.ActualWidth) continue;

                if (ReferenceEquals(child, drag.Button) || !IsMovableFooterButton(child)) return;

                Glide(RootBorder, drag.Button, new Panel[] { FooterIcons }, () =>
                {
                    FooterIcons.Children.Remove(drag.Button);
                    FooterIcons.Children.Insert(i, drag.Button);
                });
                return;
            }
        }

        private void FooterSurface_MouseUp(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            EndFooterDrag();
        }

        private void FooterSurface_LostCapture(object sender, MouseEventArgs e)
        {
            if (_footerDrag is null || !ReferenceEquals(e.OriginalSource, RootBorder)) return;
            EndFooterDrag();
        }

        /// <summary>Writes the footer's new order back, buttons the footer is not showing kept out of it.</summary>
        private void EndFooterDrag()
        {
            var drag = _footerDrag;
            if (drag is null) return;
            _footerDrag = null;

            RootBorder.MouseMove         -= FooterSurface_MouseMove;
            RootBorder.MouseLeftButtonUp -= FooterSurface_MouseUp;
            RootBorder.LostMouseCapture  -= FooterSurface_LostCapture;
            if (Mouse.Captured is not null) Mouse.Capture(null);

            drag.Layer.Remove(drag.Ghost);
            drag.Button.Opacity = 1.0;

            var order = FooterIcons.Children.OfType<Button>()
                .Select(b => b.Tag switch
                {
                    FooterPlace place         => place.Key,
                    CustomFooterButton custom => custom.Key,
                    _                         => null,
                })
                .OfType<string>()
                .ToList();

            if (!order.SequenceEqual(Settings.FooterButtons, StringComparer.OrdinalIgnoreCase))
            {
                Settings.FooterButtons = order;
                _settingsService.SaveDeferred();
                LogService.Debug($"Footer reordered: {string.Join(", ", order)}.");
            }

            ReleaseDeactivationGuard(dismissIfFocusLost: false);
        }

        // ── The copy in the hand ─────────────────────────────────────────────

        private sealed class DragGhost : Adorner
        {
            private readonly Image          _image;
            private readonly ScaleTransform _scale = new(1.06, 1.06);
            private readonly Size           _size;
            private Point _at;

            /// <param name="size">The tile's own size, which a wide or large tile makes more than one cell.</param>
            public DragGhost(UIElement surface, ImageSource snapshot, Size size) : base(surface)
            {
                IsHitTestVisible = false;
                _size = size;

                _image = new Image
                {
                    Source                = snapshot,
                    Width                 = size.Width,
                    Height                = size.Height,
                    Opacity               = 0.92,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform       = _scale,
                    Effect                = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Opacity = 0.4, Direction = 270 },
                };

                AddVisualChild(_image);
            }

            public void MoveTo(Point at)
            {
                _at = at;
                InvalidateArrange();
            }

            public void SetMerging(bool merging)
            {
                var span = TimeSpan.FromMilliseconds(120);
                double to = merging ? 0.86 : 1.06;
                _scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(to, span));
                _scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(to, span));
            }

            protected override int VisualChildrenCount => 1;

            protected override Visual GetVisualChild(int index) => _image;

            protected override Size MeasureOverride(Size constraint)
            {
                _image.Measure(_size);
                return AdornedElement.RenderSize;
            }

            protected override Size ArrangeOverride(Size finalSize)
            {
                _image.Arrange(new Rect(_at, _size));
                return finalSize;
            }
        }
    }
}
