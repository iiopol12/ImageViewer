using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ImageViewer.Controls.Waterfall;
using ImageViewer.Models;

namespace ImageViewer.Controls
{
    public partial class WaterfallView : UserControl
    {
        private const double SelectionDragThreshold = 4;

        private bool _isSelecting;
        private bool _selectionHasDragged;
        private Point _selectionStart;
        private INotifyCollectionChanged? _collectionChanged;
        private readonly HashSet<ImageInfo> _attachedItems = new();
        private readonly DispatcherTimer _itemsRebuildTimer;
        private readonly DispatcherTimer _aspectRefreshTimer;
        private readonly DispatcherTimer _visibleItemsTimer;
        private bool _pendingReset = true;
        private string _lastVisibleItemsSignature = string.Empty;
        private readonly LinearGradientBrush _skeletonBrush;

        public event EventHandler<IReadOnlyList<WaterfallThumbnailRequest>>? ThumbnailsNeeded;

        public WaterfallView()
        {
            InitializeComponent();

            _itemsRebuildTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(40) };
            _itemsRebuildTimer.Tick += (_, _) =>
            {
                _itemsRebuildTimer.Stop();
                RebuildItemsNow();
            };
            _aspectRefreshTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(80) };
            _aspectRefreshTimer.Tick += (_, _) =>
            {
                _aspectRefreshTimer.Stop();
                TilePanel.RefreshAspects();
            };
            _visibleItemsTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            _visibleItemsTimer.Tick += (_, _) =>
            {
                _visibleItemsTimer.Stop();
                RaiseVisibleItemsChanged();
            };

            _skeletonBrush = CreateSkeletonBrush();
            Resources["WaterfallSkeletonBrush"] = _skeletonBrush;

            TilePanel.TileStyle = (Style)FindResource("WaterfallTileStyle");
            TilePanel.ScrollOwner = WaterfallScroll;
            TilePanel.Mode = LayoutMode;
            TilePanel.ItemSize = ItemSize;
            TilePanel.ShowFileName = ShowFileName;
            TilePanel.RealizationChanged += (_, _) => ScheduleVisibleItemsChanged();
            TilePanel.AddHandler(MouseLeftButtonUpEvent, new MouseButtonEventHandler(TilePanel_MouseLeftButtonUp));
            WaterfallScroll.ScrollChanged += WaterfallScroll_ScrollChanged;

            Loaded += (_, _) =>
            {
                RebuildItems();
                ScheduleVisibleItemsChanged();
                UpdateSkeletonAnimation();
            };
            Unloaded += (_, _) => _skeletonBrush.BeginAnimation(Brush.OpacityProperty, null);
            IsVisibleChanged += (_, _) => UpdateSkeletonAnimation();
        }

        public static readonly DependencyProperty ItemsSourceProperty =
            DependencyProperty.Register(nameof(ItemsSource), typeof(IEnumerable), typeof(WaterfallView),
                new PropertyMetadata(null, OnItemsSourceChanged));

        public IEnumerable? ItemsSource
        {
            get => (IEnumerable?)GetValue(ItemsSourceProperty);
            set => SetValue(ItemsSourceProperty, value);
        }

        public static readonly DependencyProperty LayoutModeProperty =
            DependencyProperty.Register(nameof(LayoutMode), typeof(WaterfallLayoutMode), typeof(WaterfallView),
                new PropertyMetadata(WaterfallLayoutMode.Masonry, (d, e) =>
                    ((WaterfallView)d).TilePanel.Mode = (WaterfallLayoutMode)e.NewValue));

        public WaterfallLayoutMode LayoutMode
        {
            get => (WaterfallLayoutMode)GetValue(LayoutModeProperty);
            set => SetValue(LayoutModeProperty, value);
        }

        public static readonly DependencyProperty ItemSizeProperty =
            DependencyProperty.Register(nameof(ItemSize), typeof(double), typeof(WaterfallView),
                new FrameworkPropertyMetadata(WaterfallLayout.DefaultItemSize,
                    FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                    (d, e) => ((WaterfallView)d).TilePanel.ItemSize = (double)e.NewValue,
                    (_, v) => WaterfallLayout.ClampItemSize((double)v)));

        public double ItemSize
        {
            get => (double)GetValue(ItemSizeProperty);
            set => SetValue(ItemSizeProperty, value);
        }

        public static readonly DependencyProperty ShowFileNameProperty =
            DependencyProperty.Register(nameof(ShowFileName), typeof(bool), typeof(WaterfallView),
                new PropertyMetadata(false, (d, e) => ((WaterfallView)d).TilePanel.ShowFileName = (bool)e.NewValue));

        public bool ShowFileName
        {
            get => (bool)GetValue(ShowFileNameProperty);
            set => SetValue(ShowFileNameProperty, value);
        }

        public static readonly DependencyProperty IsActiveProperty =
            DependencyProperty.Register(nameof(IsActive), typeof(bool), typeof(WaterfallView),
                new PropertyMetadata(false, (d, e) => ((WaterfallView)d).OnIsActiveChanged((bool)e.NewValue)));

        public bool IsActive
        {
            get => (bool)GetValue(IsActiveProperty);
            set => SetValue(IsActiveProperty, value);
        }

        public static readonly DependencyProperty CurrentIndexProperty =
            DependencyProperty.Register(nameof(CurrentIndex), typeof(int), typeof(WaterfallView), new PropertyMetadata(-1));

        public int CurrentIndex
        {
            get => (int)GetValue(CurrentIndexProperty);
            set => SetValue(CurrentIndexProperty, value);
        }

        public static readonly DependencyProperty ItemClickCommandProperty =
            DependencyProperty.Register(nameof(ItemClickCommand), typeof(ICommand), typeof(WaterfallView),
                new PropertyMetadata(null));

        public ICommand? ItemClickCommand
        {
            get => (ICommand?)GetValue(ItemClickCommandProperty);
            set => SetValue(ItemClickCommandProperty, value);
        }

        private static readonly DependencyPropertyKey SelectedCountPropertyKey =
            DependencyProperty.RegisterReadOnly(nameof(SelectedCount), typeof(int), typeof(WaterfallView),
                new PropertyMetadata(0));

        public static readonly DependencyProperty SelectedCountProperty = SelectedCountPropertyKey.DependencyProperty;

        public int SelectedCount
        {
            get => (int)GetValue(SelectedCountProperty);
            private set => SetValue(SelectedCountPropertyKey, value);
        }

        private static readonly DependencyPropertyKey HasSelectionPropertyKey =
            DependencyProperty.RegisterReadOnly(nameof(HasSelection), typeof(bool), typeof(WaterfallView),
                new PropertyMetadata(false));

        public static readonly DependencyProperty HasSelectionProperty = HasSelectionPropertyKey.DependencyProperty;

        public bool HasSelection
        {
            get => (bool)GetValue(HasSelectionProperty);
            private set => SetValue(HasSelectionPropertyKey, value);
        }

        internal ScrollViewer? ScrollViewer => WaterfallScroll;

        private static void OnItemsSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is WaterfallView control)
            {
                control.DetachItems();
                control.AttachItems(e.NewValue as IEnumerable);
                control._pendingReset = true;
                control.RebuildItems();
                control.UpdateSelectionState();
            }
        }

        private void RebuildItems()
        {
            _itemsRebuildTimer.Stop();
            _itemsRebuildTimer.Start();
        }

        private void RebuildItemsNow()
        {
            var images = ItemsSource?.OfType<ImageInfo>().ToList() ?? new List<ImageInfo>();
            var reset = _pendingReset;
            _pendingReset = false;
            TilePanel.SetItems(images, keepAnchor: !reset);
            if (reset)
            {
                var current = CurrentIndex;
                if (IsActive && current >= 0 && current < images.Count)
                {
                    TilePanel.CursorIndex = current;
                    TilePanel.ScrollIntoView(current, center: true);
                }
                else
                {
                    TilePanel.CursorIndex = -1;
                    WaterfallScroll.ScrollToVerticalOffset(0);
                }
            }

            ScheduleVisibleItemsChanged();
        }

        private void AttachItems(IEnumerable? items)
        {
            if (items == null)
                return;

            if (items is INotifyCollectionChanged collectionChanged)
            {
                _collectionChanged = collectionChanged;
                collectionChanged.CollectionChanged += ItemsSource_CollectionChanged;
            }

            foreach (var item in items.OfType<ImageInfo>())
            {
                AttachItem(item);
            }
        }

        private void DetachItems()
        {
            if (_collectionChanged != null)
            {
                _collectionChanged.CollectionChanged -= ItemsSource_CollectionChanged;
                _collectionChanged = null;
            }

            foreach (var item in _attachedItems)
            {
                item.PropertyChanged -= Item_PropertyChanged;
            }

            _attachedItems.Clear();
        }

        private void ItemsSource_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == NotifyCollectionChangedAction.Reset)
            {
                foreach (var item in _attachedItems)
                {
                    item.PropertyChanged -= Item_PropertyChanged;
                }

                _attachedItems.Clear();
                if (sender is IEnumerable all)
                {
                    foreach (var item in all.OfType<ImageInfo>())
                    {
                        AttachItem(item);
                    }
                }

                _pendingReset = true;
            }
            else
            {
                if (e.OldItems != null)
                {
                    foreach (var item in e.OldItems.OfType<ImageInfo>())
                    {
                        if (_attachedItems.Remove(item))
                        {
                            item.PropertyChanged -= Item_PropertyChanged;
                        }
                    }
                }

                if (e.NewItems != null)
                {
                    foreach (var item in e.NewItems.OfType<ImageInfo>())
                    {
                        AttachItem(item);
                    }
                }
            }

            RebuildItems();
            UpdateSelectionState();
        }

        private void AttachItem(ImageInfo item)
        {
            if (_attachedItems.Add(item))
            {
                item.PropertyChanged += Item_PropertyChanged;
            }
        }

        private void Item_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(ImageInfo.IsSelected):
                    UpdateSelectionState();
                    break;
                case nameof(ImageInfo.Thumbnail):
                case nameof(ImageInfo.WaterfallThumbnail):
                case nameof(ImageInfo.OriginalWidth):
                case nameof(ImageInfo.OriginalHeight):
                    if (!_aspectRefreshTimer.IsEnabled)
                    {
                        _aspectRefreshTimer.Start();
                    }
                    break;
            }
        }

        private void UpdateSelectionState()
        {
            var count = 0;
            foreach (var item in _attachedItems)
            {
                if (item.IsSelected)
                {
                    count++;
                }
            }

            SelectedCount = count;
            HasSelection = count > 0;
        }

        private void WaterfallScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (Math.Abs(e.VerticalChange) > 0.01 || Math.Abs(e.ViewportHeightChange) > 0.01)
            {
                TilePanel.OnViewportChanged();
            }

            if (IsActive)
            {
                ScheduleVisibleItemsChanged();
            }
        }

        private void OnIsActiveChanged(bool active)
        {
            if (active)
            {
                TilePanel.OnViewportChanged();
                ScheduleVisibleItemsChanged();
                RevealCurrent();
            }

            UpdateSkeletonAnimation();
        }

        private void RevealCurrent()
        {
            var index = CurrentIndex;
            if (index < 0 || index >= TilePanel.Items.Count || _itemsRebuildTimer.IsEnabled)
            {
                return;
            }

            TilePanel.CursorIndex = index;
            var visible = TilePanel.GetVisibleIndices();
            if (!visible.Contains(index))
            {
                TilePanel.ScrollIntoView(index, center: true);
            }

            Dispatcher.BeginInvoke(new Action(() => TilePanel.GetRealizedTile(index)?.Flash()), DispatcherPriority.ContextIdle);
        }

        public bool HandleKey(Key key, ModifierKeys modifiers)
        {
            if (!IsActive)
                return false;

            var count = TilePanel.Items.Count;
            if (count == 0)
                return false;

            if (modifiers == ModifierKeys.Control && key == Key.A)
            {
                foreach (var item in TilePanel.Items)
                {
                    item.IsSelected = true;
                }

                UpdateSelectionState();
                return true;
            }

            if (modifiers != ModifierKeys.None)
                return false;

            var cursor = TilePanel.CursorIndex;
            if (cursor < 0 || cursor >= count)
            {
                switch (key)
                {
                    case Key.Left:
                    case Key.Right:
                    case Key.Up:
                    case Key.Down:
                    case Key.Enter:
                    case Key.Space:
                        var visible = TilePanel.GetVisibleIndices();
                        var start = visible.Contains(CurrentIndex) ? CurrentIndex : visible.Count > 0 ? visible[0] : 0;
                        MoveCursor(start);
                        return true;
                }
            }

            switch (key)
            {
                case Key.Left:
                    MoveCursor(Math.Max(0, cursor - 1));
                    return true;
                case Key.Right:
                    MoveCursor(Math.Min(count - 1, cursor + 1));
                    return true;
                case Key.Up:
                case Key.Down:
                {
                    var neighbor = WaterfallLayout.FindVerticalNeighbor(TilePanel.Rects, cursor, key == Key.Down ? 1 : -1);
                    if (neighbor >= 0)
                    {
                        MoveCursor(neighbor);
                    }
                    else
                    {
                        TilePanel.ScrollIntoView(cursor, center: false);
                    }

                    return true;
                }
                case Key.Home:
                    MoveCursor(0);
                    return true;
                case Key.End:
                    MoveCursor(count - 1);
                    return true;
                case Key.PageUp:
                case Key.PageDown:
                    MoveCursor(FindPageTarget(cursor, key == Key.PageDown ? 1 : -1));
                    return true;
                case Key.Enter:
                    ClearSelection();
                    OpenIndex(cursor);
                    return true;
                case Key.Space:
                {
                    var item = TilePanel.Items[cursor];
                    item.IsSelected = !item.IsSelected;
                    return true;
                }
            }

            return false;
        }

        private void MoveCursor(int index)
        {
            if (index < 0 || index >= TilePanel.Items.Count)
                return;

            TilePanel.CursorIndex = index;
            TilePanel.ScrollIntoView(index, center: false);
        }

        private int FindPageTarget(int cursor, int direction)
        {
            var rects = TilePanel.Rects;
            if (cursor < 0 || cursor >= rects.Count)
                return cursor;

            var current = rects[cursor];
            var viewport = WaterfallScroll.ViewportHeight > 0 ? WaterfallScroll.ViewportHeight : ActualHeight;
            var targetY = current.Y + direction * viewport * 0.9;
            var best = cursor;
            var bestScore = double.MaxValue;
            for (var i = 0; i < rects.Count; i++)
            {
                var r = rects[i];
                if (direction > 0 ? r.Y <= current.Y : r.Y >= current.Y)
                    continue;

                var score = Math.Abs(r.Y - targetY) + Math.Abs(r.CenterX - current.CenterX) * 4;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = i;
                }
            }

            return best;
        }

        private void ScheduleVisibleItemsChanged()
        {
            _visibleItemsTimer.Stop();
            _visibleItemsTimer.Start();
        }

        private void RaiseVisibleItemsChanged()
        {
            if (!IsActive)
            {
                return;
            }

            var items = TilePanel.Items;
            var inView = TilePanel.GetVisibleIndices();
            var around = TilePanel.GetVisibleIndices(0.5);
            var ordered = new List<int>(around.Count);
            var seen = new HashSet<int>();
            foreach (var i in inView)
            {
                if (seen.Add(i))
                    ordered.Add(i);
            }

            var firstInView = inView.Count > 0 ? TilePanel.GetRect(inView[0])?.Y ?? 0 : 0;
            foreach (var i in around.OrderBy(i => (TilePanel.GetRect(i)?.Y ?? 0) < firstInView ? 1 : 0))
            {
                if (seen.Add(i))
                    ordered.Add(i);
            }

            var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            var requests = new List<WaterfallThumbnailRequest>(ordered.Count);
            foreach (var i in ordered)
            {
                if (i >= items.Count || TilePanel.GetRect(i) is not { } rect)
                    continue;

                requests.Add(new WaterfallThumbnailRequest(items[i], BucketDecodeWidth(rect.Width * dpi)));
            }

            if (requests.Count == 0)
            {
                return;
            }

            var signature = string.Join("|", requests.Select(r => r.Item.CacheKey + "@" + r.DecodeWidth));
            if (string.Equals(signature, _lastVisibleItemsSignature, StringComparison.Ordinal))
            {
                return;
            }

            _lastVisibleItemsSignature = signature;
            ThumbnailsNeeded?.Invoke(this, requests);
        }

        private static int BucketDecodeWidth(double devicePixels)
        {
            var bucket = (int)Math.Ceiling(Math.Max(1, devicePixels) / 64.0) * 64;
            return Math.Clamp(bucket, 128, 768);
        }

        private static LinearGradientBrush CreateSkeletonBrush()
        {
            var brush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1)
            };
            brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x25, 0x25, 0x28), 0.2));
            brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x30, 0x30, 0x34), 0.5));
            brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x25, 0x25, 0x28), 0.8));
            return brush;
        }

        private void UpdateSkeletonAnimation()
        {
            if (IsActive && IsVisible)
            {
                var pulse = new DoubleAnimation(1.0, 0.55, TimeSpan.FromMilliseconds(900))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                };
                Timeline.SetDesiredFrameRate(pulse, 20);
                _skeletonBrush.BeginAnimation(Brush.OpacityProperty, pulse);
            }
            else
            {
                _skeletonBrush.BeginAnimation(Brush.OpacityProperty, null);
            }
        }

        public void HandleZoomWithMouseWheel(MouseWheelEventArgs e)
        {
            const double ZoomFactor = 0.1;

            if (!IsActive || ItemsSource == null)
                return;

            var current = ItemSize;
            var next = WaterfallLayout.ClampItemSize(current * (e.Delta > 0 ? 1 + ZoomFactor : 1 - ZoomFactor));
            if (Math.Abs(next - current) < 0.5)
                return;

            var mouseInPanel = e.GetPosition(TilePanel);
            var index = TilePanel.IndexAt(mouseInPanel);
            if (index < 0)
            {
                var visible = TilePanel.GetVisibleIndices();
                index = visible.Count > 0 ? visible[0] : -1;
            }

            if (index >= 0 && TilePanel.GetRect(index) is { } rect)
            {
                TilePanel.SetAnchor(index, rect.Y - WaterfallScroll.VerticalOffset);
            }

            ItemSize = next;
        }

        private void TilePanel_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!IsActive)
                return;

            if (_isSelecting && _selectionHasDragged)
            {
                e.Handled = true;
                return;
            }

            var tile = FindVisualAncestor<WaterfallTile>(e.OriginalSource as DependencyObject);
            if (tile?.Item is not ImageInfo imageInfo || tile.Index < 0)
                return;

            TilePanel.CursorIndex = tile.Index;

            var modifiers = Keyboard.Modifiers;
            var ctrlPressed = (modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            var shiftPressed = (modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;

            if (ctrlPressed)
            {
                imageInfo.IsSelected = !imageInfo.IsSelected;
                e.Handled = true;
                return;
            }

            if (shiftPressed && imageInfo.IsSelected)
            {
                imageInfo.IsSelected = false;
                e.Handled = true;
                return;
            }

            ClearSelection();
            OpenIndex(tile.Index);
            e.Handled = true;
        }

        private void OpenIndex(int panelIndex)
        {
            var items = TilePanel.Items;
            if (panelIndex < 0 || panelIndex >= items.Count)
                return;

            var index = GetItemIndex(items[panelIndex]);
            if (index >= 0 && ItemClickCommand?.CanExecute(index) == true)
            {
                ItemClickCommand.Execute(index);
            }
        }

        private int GetItemIndex(ImageInfo imageInfo)
        {
            if (ItemsSource is IList list)
            {
                return list.IndexOf(imageInfo);
            }

            return ItemsSource?.OfType<ImageInfo>().ToList().IndexOf(imageInfo) ?? -1;
        }

        private void WaterfallScrollViewer_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!IsActive || WaterfallSelectionCanvas == null)
                return;

            if (e.OriginalSource is not DependencyObject source)
                return;

            if (FindVisualAncestor<ScrollBar>(source) != null ||
                FindVisualAncestor<Thumb>(source) != null ||
                FindVisualAncestor<RepeatButton>(source) != null)
            {
                return;
            }

            if (FindVisualAncestor<WaterfallTile>(source) != null)
                return;

            _isSelecting = true;
            _selectionHasDragged = false;
            _selectionStart = e.GetPosition(WaterfallSelectionCanvas);

            HideSelectionVisual();
            WaterfallScroll.CaptureMouse();
            e.Handled = true;
        }

        private void WaterfallScrollViewer_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (!_isSelecting || WaterfallSelectionCanvas == null || WaterfallSelectionBorder == null)
                return;

            var currentPoint = e.GetPosition(WaterfallSelectionCanvas);
            var delta = currentPoint - _selectionStart;
            if (!_selectionHasDragged)
            {
                if (Math.Abs(delta.X) < SelectionDragThreshold && Math.Abs(delta.Y) < SelectionDragThreshold)
                {
                    return;
                }

                _selectionHasDragged = true;
                WaterfallSelectionBorder.Visibility = Visibility.Visible;
            }

            UpdateSelectionVisual(GetSelectionRect(_selectionStart, currentPoint));
            e.Handled = true;
        }

        private void WaterfallScrollViewer_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_isSelecting || WaterfallSelectionCanvas == null)
                return;

            if (WaterfallScroll.IsMouseCaptured)
            {
                WaterfallScroll.ReleaseMouseCapture();
            }

            var selectionRect = GetSelectionRect(_selectionStart, e.GetPosition(WaterfallSelectionCanvas));
            HideSelectionVisual();

            if (_selectionHasDragged)
            {
                ToggleSelection(selectionRect);
            }
            else
            {
                ClearSelection();
            }

            _isSelecting = false;
            _selectionHasDragged = false;
            e.Handled = true;
        }

        private void ClearSelection()
        {
            foreach (var img in _attachedItems)
            {
                if (img.IsSelected)
                {
                    img.IsSelected = false;
                }
            }

            UpdateSelectionState();
        }

        private Rect GetSelectionRect(Point start, Point end)
        {
            var x1 = Math.Min(start.X, end.X);
            var y1 = Math.Min(start.Y, end.Y);
            var x2 = Math.Max(start.X, end.X);
            var y2 = Math.Max(start.Y, end.Y);

            if (WaterfallSelectionCanvas.ActualWidth > 0 && WaterfallSelectionCanvas.ActualHeight > 0)
            {
                var maxX = WaterfallSelectionCanvas.ActualWidth;
                var maxY = WaterfallSelectionCanvas.ActualHeight;
                x1 = Math.Clamp(x1, 0, maxX);
                y1 = Math.Clamp(y1, 0, maxY);
                x2 = Math.Clamp(x2, 0, maxX);
                y2 = Math.Clamp(y2, 0, maxY);
            }

            return new Rect(new Point(x1, y1), new Point(x2, y2));
        }

        private void UpdateSelectionVisual(Rect rect)
        {
            Canvas.SetLeft(WaterfallSelectionBorder, rect.X);
            Canvas.SetTop(WaterfallSelectionBorder, rect.Y);
            WaterfallSelectionBorder.Width = rect.Width;
            WaterfallSelectionBorder.Height = rect.Height;
        }

        private void HideSelectionVisual()
        {
            WaterfallSelectionBorder.Visibility = Visibility.Collapsed;
            WaterfallSelectionBorder.Width = 0;
            WaterfallSelectionBorder.Height = 0;
        }

        private void ToggleSelection(Rect selectionRect)
        {
            if (selectionRect.Width <= 0 || selectionRect.Height <= 0)
            {
                return;
            }

            var panelRect = WaterfallSelectionCanvas.TransformToVisual(TilePanel).TransformBounds(selectionRect);
            var items = TilePanel.Items;
            foreach (var index in TilePanel.IndicesIntersecting(panelRect))
            {
                if (index < items.Count)
                {
                    items[index].IsSelected = !items[index].IsSelected;
                }
            }

            UpdateSelectionState();
        }

        private static T? FindVisualAncestor<T>(DependencyObject? source) where T : DependencyObject
        {
            var current = source;
            while (current != null)
            {
                if (current is T typed)
                    return typed;
                current = current is Visual || current is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }
            return null;
        }
    }
}
