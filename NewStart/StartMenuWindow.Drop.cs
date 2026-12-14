using System.IO;
using System.Windows;
using System.Windows.Media;
using NewStart.Models;
using NewStart.Services;

namespace NewStart
{
    /// <summary>
    /// Files, folders and web addresses dropped onto the menu from somewhere else — Explorer, the
    /// desktop, a browser's address bar — are pinned, into the group they were dropped on.
    /// <para>
    /// The menu is never open when a drag starts in another window, since clicking that window
    /// puts it away. Holding the drag over the taskbar's Start button opens it
    /// (<see cref="Hooks.StartButtonRightClick.DragHovered"/>), and the drop lands here.
    /// </para>
    /// </summary>
    public partial class StartMenuWindow
    {
        /// <summary>
        /// Whether the drag being held over the menu can be pinned, worked out once per drag.
        /// DragOver fires on every mouse move, and answering it meant asking the disk about every
        /// dragged path each time — on an offline share, a stall of the menu per move.
        /// </summary>
        private object? _dragProbeData;
        private bool    _dragProbeUsable;

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            if (!ReferenceEquals(_dragProbeData, e.Data))
            {
                _dragProbeData   = e.Data;
                _dragProbeUsable = CouldPin(e.Data);
            }

            e.Effects = _dragProbeUsable ? DragDropEffects.Link : DragDropEffects.None;

            // Pinned is where it will go, so that is what to show while it is held over the menu.
            if (e.Effects != DragDropEffects.None && _view != View.Pinned && !_transitioning && !IsCompact)
                ShowView(View.Pinned, animate: true);

            e.Handled = true;
        }

        /// <summary>
        /// A cheap look at what is being dragged: file paths or a web address, without touching
        /// the disk. The drop itself still checks each path exists before pinning it.
        /// </summary>
        private static bool CouldPin(IDataObject data)
        {
            try
            {
                if (data.GetDataPresent(DataFormats.FileDrop))
                    return data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 };

                return data.GetDataPresent(DataFormats.UnicodeText) &&
                       data.GetData(DataFormats.UnicodeText) is string text &&
                       Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) &&
                       (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
            }
            catch
            {
                return false;
            }
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            _dragProbeData = null;
            var targets = DroppedTargets(e.Data);
            e.Handled = true;
            if (targets.Count == 0) return;

            EnsurePinnedBuilt();
            if (_groupPanels.Count == 0) return;

            var point = e.GetPosition(RootBorder);
            var group = _groupPanels.FirstOrDefault(p => p.Zone.IsVisible &&
                            BoundsIn(p.Zone, RootBorder).Contains(point)) ?? _groupPanels[0];

            int added = 0;
            foreach (var target in targets)
            {
                // A shortcut to an app that is in the index is pinned as that app, not as a file.
                var app = File.Exists(target)
                    ? _index.Apps.FirstOrDefault(a => string.Equals(a.FilePath, target, StringComparison.OrdinalIgnoreCase))
                    : null;

                if (app is not null)
                {
                    if (PinnedTileFor(app) is not null) continue;
                    group.Wrap.Children.Add(BuildAppTile(app));
                }
                else
                {
                    var link = Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme.StartsWith("http")
                        ? PinnedLink.ForWebsite(target)
                        : PinnedLink.ForPath(target);
                    if (link is null || PinnedTileFor(link) is not null) continue;
                    group.Wrap.Children.Add(BuildLinkTile(link));
                }

                added++;
            }

            if (added == 0) return;

            UpdateEmptyStates();
            SaveGroups();
            LogService.Info($"Pinned {added} dropped item(s).");

            // Brought to the front: a drop from Explorer leaves Explorer in the foreground.
            Activate();
        }

        /// <summary>What a drag carries that could be pinned: paths that exist, or a web address.</summary>
        private static List<string> DroppedTargets(IDataObject data)
        {
            var targets = new List<string>();

            try
            {
                if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] paths)
                {
                    targets.AddRange(paths.Where(p => File.Exists(p) || Directory.Exists(p)));
                }
                else if (data.GetDataPresent(DataFormats.UnicodeText) &&
                         data.GetData(DataFormats.UnicodeText) is string text &&
                         Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) &&
                         (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                {
                    targets.Add(uri.ToString());
                }
            }
            catch (Exception ex)
            {
                // Some sources offer a format and then fail to render it.
                LogService.Debug($"Could not read what was dragged in: {ex.Message}");
            }

            return targets;
        }
    }
}
