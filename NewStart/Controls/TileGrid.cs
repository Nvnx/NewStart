using System.Windows;
using System.Windows.Controls;
using NewStart.Models;

namespace NewStart.Controls
{
    /// <summary>
    /// The pinned grid's panel: a fixed number of square cells a row, and tiles that cover one
    /// cell, two side by side, or a two-by-two block.
    /// <para>
    /// Each tile, in order, takes the first free place it fits, reading left to right and down.
    /// A small tile after a wide one can therefore land before it, in the cell at the end of a row
    /// the wide one was too big for. Keeping strict order instead was tried, and left exactly that
    /// cell empty — a hole in the grid that read as a missing tile.
    /// </para>
    /// </summary>
    public sealed class TileGrid : Panel
    {
        public static readonly DependencyProperty ColumnsProperty = DependencyProperty.Register(
            nameof(Columns), typeof(int), typeof(TileGrid),
            new FrameworkPropertyMetadata(5, FrameworkPropertyMetadataOptions.AffectsMeasure));

        public static readonly DependencyProperty SpanProperty = DependencyProperty.RegisterAttached(
            "Span", typeof(TileSpan), typeof(TileGrid),
            new FrameworkPropertyMetadata(TileSpan.Small, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

        public static TileSpan GetSpan(UIElement element)                 => (TileSpan)element.GetValue(SpanProperty);
        public static void     SetSpan(UIElement element, TileSpan value) => element.SetValue(SpanProperty, value);

        public int Columns
        {
            get => (int)GetValue(ColumnsProperty);
            set => SetValue(ColumnsProperty, value);
        }

        /// <summary>The side of one cell, in DIPs.</summary>
        public double Cell { get; init; } = 86;

        /// <summary>Cells across and down for <paramref name="span"/>.</summary>
        public static (int Across, int Down) CellsOf(TileSpan span) => span switch
        {
            TileSpan.Wide  => (2, 1),
            TileSpan.Large => (2, 2),
            _              => (1, 1),
        };

        private Rect[] _slots = Array.Empty<Rect>();

        protected override Size MeasureOverride(Size availableSize)
        {
            int rows = Place();

            for (int i = 0; i < InternalChildren.Count; i++)
                InternalChildren[i].Measure(_slots[i].Size);

            return new Size(Math.Max(1, Columns) * Cell, rows * Cell);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (_slots.Length != InternalChildren.Count) Place();

            for (int i = 0; i < InternalChildren.Count; i++)
                InternalChildren[i].Arrange(_slots[i]);

            return finalSize;
        }

        /// <summary>Works out every child's slot; returns how many rows they take.</summary>
        private int Place()
        {
            int columns = Math.Max(1, Columns);
            var taken   = new List<bool[]>();
            _slots      = new Rect[InternalChildren.Count];

            int rows = 0;

            for (int i = 0; i < InternalChildren.Count; i++)
            {
                var child = InternalChildren[i];
                if (child.Visibility == Visibility.Collapsed) continue;

                var (across, down) = CellsOf(GetSpan(child));
                across = Math.Min(across, columns);

                // The first free place from the top, gaps included.
                int row = 0, col = 0;
                while (!Fits(taken, row, col, across, down, columns))
                {
                    if (++col + across > columns) { col = 0; row++; }
                }

                for (int r = row; r < row + down; r++)
                {
                    while (taken.Count <= r) taken.Add(new bool[columns]);
                    for (int c = col; c < col + across; c++) taken[r][c] = true;
                }

                _slots[i] = new Rect(col * Cell, row * Cell, across * Cell, down * Cell);
                rows      = Math.Max(rows, row + down);
            }

            return rows;
        }

        private static bool Fits(List<bool[]> taken, int row, int col, int across, int down, int columns)
        {
            if (col + across > columns) return false;

            for (int r = row; r < row + down && r < taken.Count; r++)
                for (int c = col; c < col + across; c++)
                    if (taken[r][c]) return false;

            return true;
        }
    }
}
