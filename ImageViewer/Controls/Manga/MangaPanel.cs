using System;
using System.Collections.Generic;
using System.Linq;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ImageViewer.Models;

namespace ImageViewer.Controls.Manga
{
    public sealed class MangaPanel : Panel
    {
        private const double BufferRatio = 1.0;

        private readonly Dictionary<int, MangaPageView> _realized = new();
        private readonly Stack<MangaPageView> _pool = new();
        private readonly List<int> _scratch = new();

        private IReadOnlyList<ImageInfo> _items = Array.Empty<ImageInfo>();
        private double[] _ratios = Array.Empty<double>();
        private double[] _tops = Array.Empty<double>();
        private double[] _heights = Array.Empty<double>();
        private double _extentHeight;
        private double _pageLeft;
        private bool _layoutDirty = true;
        private bool _refreshPending;
        private double _pageWidth = 800;
        private double _gap = 4;
        private ScrollViewer? _scrollOwner;

        private Anchor? _pendingAnchor;
        private double _pendingOffsetY = double.NaN;
        private double _pendingOffsetX = double.NaN;
        private bool _pendingIsExplicit;
        private double _offsetBeforeCompensation;

        private double _requestedOffset = double.NaN;
        private bool _requestedOffsetClearPending;

        private readonly record struct Anchor(
            int Index,
            double RatioY,
            double ViewportY,
            double ViewportYRatio,
            double RatioX,
            double ViewportX,
            bool Explicit);

        public MangaPanel()
        {
            UseLayoutRounding = true;
        }

        public event EventHandler<double>? AnchorScrolled;

        public event Action<double, double>? OffsetCompensated;

        public IReadOnlyList<ImageInfo> Items => _items;

        public int Count => _items.Count;

        public double PageWidth
        {
            get => _pageWidth;
            set
            {
                value = Math.Max(40, Math.Round(value));
                if (Math.Abs(_pageWidth - value) < 0.5)
                {
                    return;
                }

                _pageWidth = value;
                MarkDirtyKeepAnchor();
            }
        }

        public double Gap
        {
            get => _gap;
            set
            {
                value = Math.Max(0, value);
                if (Math.Abs(_gap - value) < 0.01)
                {
                    return;
                }

                _gap = value;
                MarkDirtyKeepAnchor();
            }
        }

        public bool IsLayoutValid => !_layoutDirty && _tops.Length == _items.Count;

        public double ExtentHeight => _extentHeight;

        public double PageLeft => _pageLeft;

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

        public void SetItems(IReadOnlyList<ImageInfo> items, bool keepAnchor = false)
        {
            if (keepAnchor)
            {
                _pendingAnchor ??= CaptureAnchor();
            }
            else
            {
                _pendingAnchor = null;
            }

            foreach (var old in _items)
            {
                old.PropertyChanged -= Item_PropertyChanged;
            }

            RecycleAll();
            _items = items.ToArray();
            foreach (var item in _items)
            {
                item.PropertyChanged += Item_PropertyChanged;
            }

            _layoutDirty = true;
            InvalidateMeasure();
        }

        public bool ScrollToAnchor(int index, double ratioY, double viewportYRatio)
        {
            if (index < 0 || index >= _items.Count)
            {
                return false;
            }

            _pendingAnchor = new Anchor(index, ratioY, 0, viewportYRatio, double.NaN, 0, Explicit: true);
            InvalidateMeasure();
            return true;
        }

        public void SetZoomAnchor(int index, double ratioX, double ratioY, double viewportX, double viewportY)
        {
            if (index < 0 || index >= _items.Count)
            {
                return;
            }

            _pendingAnchor = new Anchor(index, ratioY, viewportY, 0, ratioX, viewportX, Explicit: false);
        }

        public void DiscardZoomAnchor()
        {
            if (!_layoutDirty && _pendingAnchor is { Explicit: false })
            {
                _pendingAnchor = null;
            }
        }

        public double GetPageTop(int index)
        {
            return index >= 0 && index < _tops.Length ? _tops[index] : 0;
        }

        public double GetPageHeight(int index)
        {
            return index >= 0 && index < _heights.Length ? _heights[index] : 0;
        }

        public int IndexAtY(double y)
        {
            var count = _tops.Length;
            if (count == 0)
            {
                return -1;
            }

            var lo = 0;
            var hi = count - 1;
            while (lo < hi)
            {
                var mid = (lo + hi + 1) / 2;
                if (_tops[mid] <= y)
                {
                    lo = mid;
                }
                else
                {
                    hi = mid - 1;
                }
            }

            return lo;
        }

        public (int Index, double Ratio) LocateY(double y)
        {
            var index = IndexAtY(y);
            if (index < 0)
            {
                return (-1, 0);
            }

            var height = Math.Max(1, _heights[index]);
            return (index, (y - _tops[index]) / height);
        }

        public List<int> GetIndexesInRange(double top, double bottom)
        {
            var result = new List<int>();
            var start = IndexAtY(top);
            if (start < 0)
            {
                return result;
            }

            for (var i = start; i < _tops.Length && _tops[i] < bottom; i++)
            {
                if (_tops[i] + _heights[i] > top)
                {
                    result.Add(i);
                }
            }

            return result;
        }

        public MangaPageView? GetRealizedPage(int index)
        {
            return _realized.TryGetValue(index, out var page) ? page : null;
        }

        private void Item_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(ImageInfo.OriginalWidth):
                case nameof(ImageInfo.OriginalHeight):
                case nameof(ImageInfo.FullImage):
                case nameof(ImageInfo.MangaSlices):
                case nameof(ImageInfo.Thumbnail):
                    ScheduleRefreshRatios();
                    break;
            }
        }

        private void ScheduleRefreshRatios()
        {
            if (_refreshPending)
            {
                return;
            }

            _refreshPending = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _refreshPending = false;
                RefreshRatios();
            }), DispatcherPriority.Background);
        }

        private void RefreshRatios()
        {
            if (_layoutDirty || _ratios.Length != _items.Count)
            {
                InvalidateMeasure();
                return;
            }

            var fresh = ComputeRatios();
            for (var i = 0; i < fresh.Length; i++)
            {
                if (Math.Abs(fresh[i] - _ratios[i]) > _ratios[i] * 0.002)
                {
                    MarkDirtyKeepAnchor();
                    return;
                }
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

        private double GetEffectiveOffset(ScrollViewer sv)
        {
            return double.IsNaN(_requestedOffset) ? sv.VerticalOffset : _requestedOffset;
        }

        private static double GetViewportHeight(ScrollViewer sv)
        {
            if (sv.ViewportHeight > 0)
            {
                return sv.ViewportHeight;
            }

            return sv.ActualHeight > 0 ? sv.ActualHeight : 800;
        }

        private static double GetViewportWidth(ScrollViewer sv)
        {
            if (sv.ViewportWidth > 0)
            {
                return sv.ViewportWidth;
            }

            return sv.ActualWidth > 0 ? sv.ActualWidth : 800;
        }

        private double[] ComputeRatios()
        {
            var count = _items.Count;
            var ratios = new double[count];
            Dictionary<int, int>? histogram = null;
            var unknown = 0;

            for (var i = 0; i < count; i++)
            {
                var ratio = MangaLayout.GetKnownHeightRatio(_items[i]);
                ratios[i] = ratio;
                if (ratio > 0)
                {
                    histogram ??= new Dictionary<int, int>();
                    var bucket = (int)Math.Round(ratio * 50);
                    histogram[bucket] = histogram.TryGetValue(bucket, out var c) ? c + 1 : 1;
                }
                else
                {
                    unknown++;
                }
            }

            if (unknown > 0)
            {
                var placeholder = MangaLayout.DefaultHeightRatio;
                if (histogram != null)
                {
                    var bestCount = -1;
                    foreach (var (bucket, c) in histogram)
                    {
                        if (c > bestCount)
                        {
                            bestCount = c;
                            placeholder = bucket / 50.0;
                        }
                    }
                }

                for (var i = 0; i < count; i++)
                {
                    if (ratios[i] <= 0)
                    {
                        ratios[i] = placeholder;
                    }
                }
            }

            for (var i = 0; i < count; i++)
            {
                ratios[i] = MangaLayout.ClampHeightRatio(ratios[i]);
            }

            return ratios;
        }

        private Anchor? CaptureAnchor()
        {
            var sv = ScrollOwner;
            if (sv == null || !IsLayoutValid || _tops.Length == 0 || GetEffectiveOffset(sv) < 0.5)
            {
                return null;
            }

            var (index, ratio) = LocateY(GetEffectiveOffset(sv));
            return index < 0 ? null : new Anchor(index, ratio, 0, 0, double.NaN, 0, Explicit: false);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var sv = ScrollOwner;
            var viewportWidth = sv != null
                ? GetViewportWidth(sv)
                : double.IsInfinity(availableSize.Width) ? 800 : availableSize.Width;
            var viewportHeight = sv != null ? GetViewportHeight(sv) : 800;

            if (_layoutDirty || _tops.Length != _items.Count)
            {
                var anchor = _pendingAnchor ?? CaptureAnchor();
                _pendingAnchor = null;

                _ratios = ComputeRatios();
                var count = _items.Count;
                _tops = new double[count];
                _heights = new double[count];
                var y = _gap;
                for (var i = 0; i < count; i++)
                {
                    _tops[i] = y;
                    _heights[i] = Math.Max(1, Math.Round(_pageWidth * _ratios[i]));
                    y += _heights[i] + _gap;
                }

                _extentHeight = count > 0 ? y : 0;
                _layoutDirty = false;

                if (anchor is { } a)
                {
                    ApplyAnchor(a, sv, viewportWidth, viewportHeight);
                }
            }
            else if (_pendingAnchor is { } requested)
            {
                _pendingAnchor = null;
                ApplyAnchor(requested, sv, viewportWidth, viewportHeight);
            }

            var offset = !double.IsNaN(_pendingOffsetY) ? _pendingOffsetY : sv != null ? GetEffectiveOffset(sv) : 0;
            Realize(offset, viewportHeight);

            foreach (var (index, page) in _realized)
            {
                page.Measure(new Size(_pageWidth, _heights[index]));
            }

            var width = Math.Max(viewportWidth, _pageWidth + _gap * 2);
            return new Size(width, _extentHeight);
        }

        private void ApplyAnchor(Anchor anchor, ScrollViewer? sv, double viewportWidth, double viewportHeight)
        {
            if (sv == null || anchor.Index < 0 || anchor.Index >= _tops.Length)
            {
                return;
            }

            var maxOffsetY = Math.Max(0, _extentHeight - viewportHeight);
            var viewportY = anchor.ViewportY + anchor.ViewportYRatio * viewportHeight;
            var target = _tops[anchor.Index] + anchor.RatioY * _heights[anchor.Index] - viewportY;
            _offsetBeforeCompensation = GetEffectiveOffset(sv);
            _pendingOffsetY = Math.Clamp(target, 0, maxOffsetY);
            _pendingIsExplicit = anchor.Explicit;

            if (!double.IsNaN(anchor.RatioX))
            {
                var extentWidth = Math.Max(viewportWidth, _pageWidth + _gap * 2);
                var left = Math.Max(_gap, (extentWidth - _pageWidth) / 2);
                var targetX = left + anchor.RatioX * _pageWidth - anchor.ViewportX;
                _pendingOffsetX = Math.Clamp(targetX, 0, Math.Max(0, extentWidth - viewportWidth));
            }
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            _pageLeft = Math.Max(_gap, Math.Floor((finalSize.Width - _pageWidth) / 2));
            foreach (var (index, page) in _realized)
            {
                page.Arrange(new Rect(_pageLeft, _tops[index], _pageWidth, _heights[index]));
            }

            var sv = ScrollOwner;
            if (sv != null && !double.IsNaN(_pendingOffsetX))
            {
                var targetX = _pendingOffsetX;
                _pendingOffsetX = double.NaN;
                sv.ScrollToHorizontalOffset(targetX);
            }

            if (!double.IsNaN(_pendingOffsetY))
            {
                var target = _pendingOffsetY;
                var isExplicit = _pendingIsExplicit;
                _pendingOffsetY = double.NaN;
                _pendingIsExplicit = false;
                if (sv != null)
                {
                    if (Math.Abs(sv.VerticalOffset - target) > 0.5)
                    {
                        sv.ScrollToVerticalOffset(target);
                        _requestedOffset = target;
                        if (!_requestedOffsetClearPending)
                        {
                            _requestedOffsetClearPending = true;
                            Dispatcher.BeginInvoke(new Action(() =>
                            {
                                _requestedOffsetClearPending = false;
                                _requestedOffset = double.NaN;
                            }), DispatcherPriority.Loaded);
                        }
                    }

                    if (isExplicit)
                    {
                        AnchorScrolled?.Invoke(this, target);
                    }
                    else
                    {
                        OffsetCompensated?.Invoke(_offsetBeforeCompensation, target);
                    }
                }
            }

            return finalSize;
        }

        private void Realize(double offset, double viewportHeight)
        {
            var buffer = viewportHeight * BufferRatio;
            var top = offset - buffer;
            var bottom = offset + viewportHeight + buffer;

            _scratch.Clear();
            foreach (var (index, _) in _realized)
            {
                if (index >= _tops.Length || _tops[index] + _heights[index] < top || _tops[index] > bottom)
                {
                    _scratch.Add(index);
                }
            }

            foreach (var index in _scratch)
            {
                Recycle(_realized[index]);
                _realized.Remove(index);
            }

            var start = Math.Max(0, IndexAtY(top));
            for (var i = start; i < _tops.Length && _tops[i] <= bottom; i++)
            {
                if (_tops[i] + _heights[i] < top)
                {
                    continue;
                }

                if (_realized.TryGetValue(i, out var existing))
                {
                    existing.Assign(_items[i], i);
                    continue;
                }

                var page = Rent();
                page.Assign(_items[i], i);
                _realized[i] = page;
            }
        }

        private MangaPageView Rent()
        {
            if (_pool.Count > 0)
            {
                var pooled = _pool.Pop();
                pooled.Visibility = Visibility.Visible;
                return pooled;
            }

            var page = new MangaPageView();
            InternalChildren.Add(page);
            return page;
        }

        private void Recycle(MangaPageView page)
        {
            page.Clear();
            page.Visibility = Visibility.Collapsed;
            _pool.Push(page);
        }

        private void RecycleAll()
        {
            foreach (var page in _realized.Values)
            {
                Recycle(page);
            }

            _realized.Clear();
        }
    }
}
