using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ImageViewer.Models;

namespace ImageViewer.Controls.Waterfall
{
    public sealed class WaterfallPanel : Panel
    {
        private const double BufferRatio = 0.6;

        private const double DefaultAspect = 0.75;

        private readonly Dictionary<int, WaterfallTile> _realized = new();
        private readonly Stack<WaterfallTile> _pool = new();
        private readonly List<int> _recycleScratch = new();

        private IReadOnlyList<ImageInfo> _items = Array.Empty<ImageInfo>();
        private double[] _aspects = Array.Empty<double>();
        private WaterfallLayoutResult _layout = WaterfallLayoutResult.Empty;
        private double _layoutWidth = -1;
        private bool _layoutDirty = true;
        private ScrollViewer? _scrollOwner;
        private Anchor? _pendingAnchor;
        private double _pendingOffset = double.NaN;

        private WaterfallLayoutMode _mode = WaterfallLayoutMode.Masonry;
        private double _itemSize = WaterfallLayout.DefaultItemSize;
        private bool _showFileName;
        private int _cursorIndex = -1;

        private readonly record struct Anchor(int Index, double ViewportY);

        public WaterfallPanel()
        {
            UseLayoutRounding = true;
            ClipToBounds = true;
        }

        public Style? TileStyle { get; set; }

        public event EventHandler? RealizationChanged;

        public IReadOnlyList<ImageInfo> Items => _items;

        public IReadOnlyList<TileRect> Rects => _layout.Rects;

        public double ExtentHeight => _layout.ExtentHeight;

        public WaterfallLayoutMode Mode
        {
            get => _mode;
            set
            {
                if (_mode == value)
                {
                    return;
                }

                _mode = value;
                MarkDirtyKeepAnchor();
            }
        }

        public double ItemSize
        {
            get => _itemSize;
            set
            {
                value = WaterfallLayout.ClampItemSize(value);
                if (Math.Abs(_itemSize - value) < 0.01)
                {
                    return;
                }

                _itemSize = value;
                MarkDirtyKeepAnchor();
            }
        }

        public bool ShowFileName
        {
            get => _showFileName;
            set
            {
                if (_showFileName == value)
                {
                    return;
                }

                _showFileName = value;
                foreach (var tile in _realized.Values)
                {
                    tile.ShowFileName = value;
                }
            }
        }

        public int CursorIndex
        {
            get => _cursorIndex;
            set
            {
                if (_cursorIndex == value)
                {
                    return;
                }

                if (_realized.TryGetValue(_cursorIndex, out var old))
                {
                    old.IsCursor = false;
                }

                _cursorIndex = value;
                if (_realized.TryGetValue(value, out var tile))
                {
                    tile.IsCursor = true;
                }
            }
        }

        public ScrollViewer? ScrollOwner
        {
            get => _scrollOwner ??= FindScrollOwner();
            set => _scrollOwner = value;
        }

        private ScrollViewer? FindScrollOwner()
        {
            DependencyObject? current = VisualTreeHelper.GetParent(this);
            while (current != null)
            {
                if (current is ScrollViewer sv)
                {
                    return sv;
                }

                current = VisualTreeHelper.GetParent(current);
            }

            return null;
        }

        public void SetItems(IReadOnlyList<ImageInfo> items, bool keepAnchor)
        {
            if (keepAnchor)
            {
                _pendingAnchor ??= CaptureAnchor();
            }
            else
            {
                _pendingAnchor = null;
            }

            RecycleAll();
            _items = items;
            _aspects = Array.Empty<double>();
            _layoutDirty = true;
            InvalidateMeasure();
        }

        public void RefreshAspects()
        {
            if (_layoutDirty || _aspects.Length != _items.Count)
            {
                InvalidateMeasure();
                return;
            }

            var fresh = ComputeAspects();
            for (var i = 0; i < fresh.Length; i++)
            {
                if (Math.Abs(fresh[i] - _aspects[i]) > 0.005)
                {
                    MarkDirtyKeepAnchor();
                    return;
                }
            }
        }

        public void SetAnchor(int index, double viewportY)
        {
            if (index >= 0 && index < _items.Count)
            {
                _pendingAnchor = new Anchor(index, viewportY);
            }
        }

        private void MarkDirtyKeepAnchor()
        {
            _pendingAnchor ??= CaptureAnchor();
            _layoutDirty = true;
            InvalidateMeasure();
        }

        public void OnViewportChanged()
        {
            InvalidateMeasure();
        }

        public TileRect? GetRect(int index)
        {
            var rects = _layout.Rects;
            return index >= 0 && index < rects.Length ? rects[index] : null;
        }

        public int IndexAt(Point point)
        {
            var rects = _layout.Rects;
            for (var i = 0; i < rects.Length; i++)
            {
                var r = rects[i];
                if (point.X >= r.X && point.X <= r.Right && point.Y >= r.Y && point.Y <= r.Bottom)
                {
                    return i;
                }
            }

            return -1;
        }

        public List<int> IndicesIntersecting(Rect area)
        {
            var result = new List<int>();
            var rects = _layout.Rects;
            for (var i = 0; i < rects.Length; i++)
            {
                var r = rects[i];
                if (r.X < area.Right && area.X < r.Right && r.Y < area.Bottom && area.Y < r.Bottom)
                {
                    result.Add(i);
                }
            }

            return result;
        }

        public List<int> GetVisibleIndices(double extraRatio = 0)
        {
            var result = new List<int>();
            var sv = ScrollOwner;
            if (sv == null)
            {
                return result;
            }

            var viewport = GetViewportHeight(sv);
            var top = sv.VerticalOffset - viewport * extraRatio;
            var bottom = sv.VerticalOffset + viewport * (1 + extraRatio);
            var rects = _layout.Rects;
            for (var i = 0; i < rects.Length; i++)
            {
                if (rects[i].Bottom >= top && rects[i].Y <= bottom)
                {
                    result.Add(i);
                }
            }

            result.Sort((a, b) => rects[a].Y.CompareTo(rects[b].Y));
            return result;
        }

        public WaterfallTile? GetRealizedTile(int index)
        {
            return _realized.TryGetValue(index, out var tile) ? tile : null;
        }

        public void ScrollIntoView(int index, bool center)
        {
            var sv = ScrollOwner;
            if (sv == null || _layoutDirty)
            {
                if (index >= 0)
                {
                    _pendingScrollIndex = index;
                    _pendingScrollCenter = center;
                }

                InvalidateMeasure();
                return;
            }

            var rect = GetRect(index);
            if (rect == null)
            {
                return;
            }

            var viewport = GetViewportHeight(sv);
            var r = rect.Value;
            double target;
            if (center)
            {
                target = r.Y + r.Height / 2 - viewport / 2;
            }
            else if (r.Y < sv.VerticalOffset)
            {
                target = r.Y - WaterfallLayout.Gap;
            }
            else if (r.Bottom > sv.VerticalOffset + viewport)
            {
                target = r.Bottom + WaterfallLayout.Gap - viewport;
            }
            else
            {
                return;
            }

            target = Math.Clamp(target, 0, Math.Max(0, _layout.ExtentHeight - viewport));
            sv.ScrollToVerticalOffset(target);
        }

        private int _pendingScrollIndex = -1;
        private bool _pendingScrollCenter;

        private static double GetViewportHeight(ScrollViewer sv)
        {
            if (sv.ViewportHeight > 0)
            {
                return sv.ViewportHeight;
            }

            return sv.ActualHeight > 0 ? sv.ActualHeight : 800;
        }

        private double[] ComputeAspects()
        {
            var count = _items.Count;
            var aspects = new double[count];
            Dictionary<int, int>? histogram = null;
            var unknown = 0;

            for (var i = 0; i < count; i++)
            {
                var a = GetKnownAspect(_items[i]);
                aspects[i] = a;
                if (a > 0)
                {
                    histogram ??= new Dictionary<int, int>();
                    var bucket = (int)Math.Round(a * 20);
                    histogram[bucket] = histogram.TryGetValue(bucket, out var c) ? c + 1 : 1;
                }
                else
                {
                    unknown++;
                }
            }

            if (unknown > 0)
            {
                var placeholder = DefaultAspect;
                if (histogram != null)
                {
                    var bestCount = -1;
                    foreach (var (bucket, c) in histogram)
                    {
                        if (c > bestCount)
                        {
                            bestCount = c;
                            placeholder = bucket / 20.0;
                        }
                    }
                }

                for (var i = 0; i < count; i++)
                {
                    if (aspects[i] <= 0)
                    {
                        aspects[i] = placeholder;
                    }
                }
            }

            return aspects;
        }

        internal static double GetKnownAspect(ImageInfo item)
        {
            var a = WaterfallTile.GetBitmapAspect(item.WaterfallThumbnail);
            if (a > 0)
            {
                return a;
            }

            a = WaterfallTile.GetBitmapAspect(item.Thumbnail);
            if (a > 0)
            {
                return a;
            }

            return item.OriginalWidth > 0 && item.OriginalHeight > 0
                ? (double)item.OriginalWidth / item.OriginalHeight
                : 0;
        }

        private Anchor? CaptureAnchor()
        {
            var sv = ScrollOwner;
            var rects = _layout.Rects;
            if (sv == null || rects.Length == 0 || sv.VerticalOffset < 1)
            {
                return null;
            }

            var offset = sv.VerticalOffset;
            if (_cursorIndex >= 0 && _cursorIndex < rects.Length)
            {
                var c = rects[_cursorIndex];
                if (c.Bottom > offset && c.Y < offset + GetViewportHeight(sv))
                {
                    return new Anchor(_cursorIndex, c.Y - offset);
                }
            }

            var best = -1;
            var bestDistance = double.MaxValue;
            for (var i = 0; i < rects.Length; i++)
            {
                var r = rects[i];
                if (r.Bottom <= offset)
                {
                    continue;
                }

                var distance = Math.Abs(r.Y - offset);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = i;
                }
            }

            return best >= 0 ? new Anchor(best, rects[best].Y - offset) : null;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var sv = ScrollOwner;
            var width = availableSize.Width;
            if (double.IsInfinity(width) || double.IsNaN(width))
            {
                width = sv?.ViewportWidth > 0 ? sv.ViewportWidth : 800;
            }

            var offset = sv?.VerticalOffset ?? 0;
            if (_layoutDirty || Math.Abs(width - _layoutWidth) > 0.5 || _aspects.Length != _items.Count)
            {
                var anchor = _pendingAnchor ?? (Math.Abs(width - _layoutWidth) > 0.5 && _layoutWidth > 0 ? CaptureAnchor() : null);
                _pendingAnchor = null;

                _aspects = ComputeAspects();
                _layout = WaterfallLayout.Compute(_aspects, width, _mode, _itemSize);
                _layoutWidth = width;
                _layoutDirty = false;

                foreach (var (index, tile) in _realized)
                {
                    if (index < _items.Count)
                    {
                        var r = _layout.Rects[index];
                        tile.Assign(_items[index], index, r.Crop, _mode, _showFileName);
                    }
                }

                if (sv != null)
                {
                    var viewport = GetViewportHeight(sv);
                    var maxOffset = Math.Max(0, _layout.ExtentHeight - viewport);
                    if (anchor is { } a && a.Index < _layout.Rects.Length)
                    {
                        offset = Math.Clamp(_layout.Rects[a.Index].Y - a.ViewportY, 0, maxOffset);
                        _pendingOffset = offset;
                    }
                    else if (offset > maxOffset)
                    {
                        offset = maxOffset;
                    }

                    if (_pendingScrollIndex >= 0 && _pendingScrollIndex < _layout.Rects.Length)
                    {
                        var r = _layout.Rects[_pendingScrollIndex];
                        offset = _pendingScrollCenter
                            ? Math.Clamp(r.Y + r.Height / 2 - viewport / 2, 0, maxOffset)
                            : Math.Clamp(r.Y - WaterfallLayout.Gap, 0, maxOffset);
                        _pendingOffset = offset;
                    }

                    _pendingScrollIndex = -1;
                }
            }

            Realize(offset, sv != null ? GetViewportHeight(sv) : 800);

            foreach (var (index, tile) in _realized)
            {
                var r = _layout.Rects[index];
                tile.Measure(new Size(r.Width, r.Height));
            }

            return new Size(width, _layout.ExtentHeight);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            foreach (var (index, tile) in _realized)
            {
                var r = _layout.Rects[index];
                tile.Arrange(new Rect(r.X, r.Y, r.Width, r.Height));
            }

            if (!double.IsNaN(_pendingOffset))
            {
                var target = _pendingOffset;
                _pendingOffset = double.NaN;
                var sv = ScrollOwner;
                if (sv != null && Math.Abs(sv.VerticalOffset - target) > 0.5)
                {
                    sv.ScrollToVerticalOffset(target);
                }
            }

            return finalSize;
        }

        private void Realize(double offset, double viewportHeight)
        {
            var rects = _layout.Rects;
            var buffer = viewportHeight * BufferRatio;
            var top = offset - buffer;
            var bottom = offset + viewportHeight + buffer;
            var changed = false;

            _recycleScratch.Clear();
            foreach (var (index, _) in _realized)
            {
                if (index >= rects.Length || index >= _items.Count || rects[index].Bottom < top || rects[index].Y > bottom)
                {
                    _recycleScratch.Add(index);
                }
            }

            foreach (var index in _recycleScratch)
            {
                Recycle(_realized[index]);
                _realized.Remove(index);
                changed = true;
            }

            for (var i = 0; i < rects.Length && i < _items.Count; i++)
            {
                var r = rects[i];
                if (r.Bottom < top || r.Y > bottom || _realized.ContainsKey(i))
                {
                    continue;
                }

                var tile = Rent();
                tile.Assign(_items[i], i, r.Crop, _mode, _showFileName);
                tile.IsCursor = i == _cursorIndex;
                _realized[i] = tile;
                changed = true;
            }

            if (changed)
            {
                RealizationChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private WaterfallTile Rent()
        {
            if (_pool.Count > 0)
            {
                var pooled = _pool.Pop();
                pooled.Visibility = Visibility.Visible;
                return pooled;
            }

            var tile = new WaterfallTile();
            if (TileStyle != null)
            {
                tile.Style = TileStyle;
            }

            InternalChildren.Add(tile);
            return tile;
        }

        private void Recycle(WaterfallTile tile)
        {
            tile.Clear();
            tile.Visibility = Visibility.Collapsed;
            _pool.Push(tile);
        }

        private void RecycleAll()
        {
            foreach (var tile in _realized.Values)
            {
                Recycle(tile);
            }

            _realized.Clear();
        }

        public IEnumerable<KeyValuePair<int, WaterfallTile>> RealizedTiles => _realized;
    }
}
