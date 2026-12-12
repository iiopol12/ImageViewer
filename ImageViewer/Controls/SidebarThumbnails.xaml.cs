using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using ImageViewer.Controls.Sidebar;
using ImageViewer.Controls.Waterfall;
using ImageViewer.Models;
using ImageViewer.ViewModels;

namespace ImageViewer.Controls
{
    public partial class SidebarThumbnails : UserControl
    {
        public const double MinSidebarWidth = 160;
        public const double MaxSidebarWidth = 360;
        public const double DefaultSidebarWidth = 220;

        private static readonly TimeSpan UserScrollGrace = TimeSpan.FromSeconds(3);

        private MainViewModel? _viewModel;
        private AppSettings? _settings;
        private ObservableCollection<ImageInfo>? _images;
        private bool _spreadMode;
        private readonly List<SidebarSpread> _spreads = new();
        private readonly Dictionary<ImageInfo, int> _spreadRowOf = new();
        private ScrollViewer? _scrollViewer;
        private DateTime _lastUserScroll = DateTime.MinValue;
        private bool _clickedInList;
        private bool _centerPending;
        private readonly DispatcherTimer _visibleTimer;
        private double _dragWidth;

        public SidebarThumbnails()
        {
            InitializeComponent();

            _visibleTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
            _visibleTimer.Tick += (_, _) =>
            {
                _visibleTimer.Stop();
                RequestVisibleThumbnails();
            };

            DataContextChanged += (_, e) => AttachViewModel(e.NewValue as MainViewModel);
            Loaded += OnLoaded;
            IsVisibleChanged += (_, _) =>
            {
                if (IsVisible)
                {
                    UpdateProgress();
                    ScheduleCenterCurrent(force: true);
                    ScheduleVisibleThumbnails();
                }
            };
            SizeChanged += (_, _) => ScheduleVisibleThumbnails();

            ThumbList.PreviewMouseWheel += (_, _) => _lastUserScroll = DateTime.UtcNow;
            ThumbList.PreviewMouseLeftButtonDown += ThumbList_PreviewMouseLeftButtonDown;
            ThumbList.PreviewMouseLeftButtonUp += ThumbList_PreviewMouseLeftButtonUp;
            ThumbList.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => _lastUserScroll = DateTime.UtcNow));
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (_scrollViewer != null)
            {
                return;
            }

            _scrollViewer = FindVisualChild<ScrollViewer>(ThumbList);
            if (_scrollViewer != null)
            {
                _scrollViewer.ScrollChanged += (_, _) =>
                {
                    UpdateLocateButton();
                    ScheduleVisibleThumbnails();
                };
            }

            ApplyMode();
            UpdateProgress();
            ScheduleCenterCurrent(force: true);
        }

        private void AttachViewModel(MainViewModel? viewModel)
        {
            if (_viewModel != null)
            {
                _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
            }

            _viewModel = viewModel;
            if (_viewModel != null)
            {
                _viewModel.PropertyChanged += ViewModel_PropertyChanged;
            }

            AttachSettings(_viewModel?.Settings);
            ApplyMode();
            UpdateProgress();
        }

        private void AttachSettings(AppSettings? settings)
        {
            if (_settings != null)
            {
                _settings.PropertyChanged -= Settings_PropertyChanged;
            }

            _settings = settings;
            if (_settings != null)
            {
                _settings.PropertyChanged += Settings_PropertyChanged;
            }
        }

        private bool IsListMode => _settings?.SidebarThumbnailMode == SidebarThumbnailMode.List;

        private void Settings_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(AppSettings.SidebarThumbnailMode))
            {
                ApplyMode();
                ScheduleCenterCurrent(force: true);
                ScheduleVisibleThumbnails();
            }
        }

        private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(MainViewModel.CurrentIndex):
                    UpdateProgress();
                    var fromClick = _clickedInList;
                    _clickedInList = false;
                    if (_spreadMode && !IsCurrentRowStart())
                    {
                        RebuildSpreads();
                        ScheduleCenterCurrent(force: true);
                        break;
                    }

                    if (!fromClick)
                    {
                        ScheduleCenterCurrent(force: false);
                    }
                    else
                    {
                        UpdateLocateButton();
                    }
                    break;
                case nameof(MainViewModel.Settings):
                    AttachSettings(_viewModel?.Settings);
                    break;
                case nameof(MainViewModel.Images):
                    ApplyMode();
                    UpdateProgress();
                    ScheduleCenterCurrent(force: true);
                    ScheduleVisibleThumbnails();
                    break;
                case nameof(MainViewModel.CurrentViewMode):
                case nameof(MainViewModel.IsDoublePage):
                    ApplyMode();
                    UpdateProgress();
                    ScheduleCenterCurrent(force: true);
                    break;
                case nameof(MainViewModel.IsMangaMode):
                case nameof(MainViewModel.SecondImage):
                    UpdateProgress();
                    break;
            }
        }

        private void ThumbList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (FindVisualParent<ScrollBar>(e.OriginalSource as DependencyObject) != null)
            {
                _lastUserScroll = DateTime.UtcNow;
            }
        }

        private void ThumbList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            var vm = _viewModel;
            if (vm == null ||
                FindVisualParent<SidebarTile>(e.OriginalSource as DependencyObject) is not { Item: { } item })
            {
                return;
            }

            var index = item.Number - 1;
            if (index < 0 || index >= vm.Images.Count || !ReferenceEquals(vm.Images[index], item))
            {
                index = vm.Images.IndexOf(item);
            }

            if (index < 0)
            {
                return;
            }

            e.Handled = true;
            if (index == vm.CurrentIndex)
            {
                return;
            }

            _clickedInList = true;
            try
            {
                vm.CurrentIndex = index;
            }
            finally
            {
                _clickedInList = false;
            }
        }

        private void ApplyMode()
        {
            var vm = _viewModel;
            var images = vm?.Images;
            if (!ReferenceEquals(_images, images))
            {
                if (_images != null)
                {
                    _images.CollectionChanged -= Images_CollectionChanged;
                }

                _images = images;
                if (_images != null)
                {
                    _images.CollectionChanged += Images_CollectionChanged;
                }
            }

            var list = IsListMode;
            _spreadMode = !list && vm?.IsDoublePage == true;

            var containerStyle = (Style)FindResource(list ? "SidebarListItemStyle" : "SidebarItemStyle");
            var template = (DataTemplate)FindResource(list ? "SidebarListTemplate" : _spreadMode ? "SidebarSpreadTemplate" : "SidebarLargeTemplate");
            if (!ReferenceEquals(ThumbList.ItemContainerStyle, containerStyle))
            {
                ThumbList.ItemContainerStyle = containerStyle;
            }

            if (!ReferenceEquals(ThumbList.ItemTemplate, template))
            {
                ThumbList.ItemTemplate = template;
            }

            if (_spreadMode)
            {
                RebuildSpreads();
            }
            else
            {
                _spreads.Clear();
                _spreadRowOf.Clear();
                if (!ReferenceEquals(ThumbList.ItemsSource, images))
                {
                    ThumbList.ItemsSource = images;
                }
            }
        }

        private void Images_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (_spreadMode)
            {
                RebuildSpreads();
            }
        }

        private void RebuildSpreads()
        {
            _spreads.Clear();
            _spreadRowOf.Clear();
            var images = _images;
            if (images == null || images.Count == 0)
            {
                ThumbList.ItemsSource = Array.Empty<SidebarSpread>();
                return;
            }

            var anchor = Math.Clamp(_viewModel?.CurrentIndex ?? 0, 0, images.Count - 1);
            var before = new List<SidebarSpread>();
            var i = anchor - 1;
            while (i >= 0)
            {
                if (i >= 1 && !images[i].IsWide && !images[i - 1].IsWide)
                {
                    before.Add(new SidebarSpread(images[i - 1], images[i]));
                    i -= 2;
                }
                else
                {
                    before.Add(new SidebarSpread(images[i], null));
                    i--;
                }
            }

            before.Reverse();
            _spreads.AddRange(before);

            i = anchor;
            while (i < images.Count)
            {
                if (i + 1 < images.Count && !images[i].IsWide && !images[i + 1].IsWide)
                {
                    _spreads.Add(new SidebarSpread(images[i], images[i + 1]));
                    i += 2;
                }
                else
                {
                    _spreads.Add(new SidebarSpread(images[i], null));
                    i++;
                }
            }

            for (var row = 0; row < _spreads.Count; row++)
            {
                _spreadRowOf[_spreads[row].Left] = row;
                if (_spreads[row].Right is { } right)
                {
                    _spreadRowOf[right] = row;
                }
            }

            ThumbList.ItemsSource = _spreads.ToArray();
        }

        private bool IsCurrentRowStart()
        {
            var vm = _viewModel;
            if (vm == null || vm.CurrentIndex < 0 || vm.CurrentIndex >= vm.Images.Count)
            {
                return true;
            }

            var current = vm.Images[vm.CurrentIndex];
            return _spreadRowOf.TryGetValue(current, out var row) && ReferenceEquals(_spreads[row].Left, current);
        }

        private object? GetCurrentListItem()
        {
            var vm = _viewModel;
            if (vm == null || vm.CurrentIndex < 0 || vm.CurrentIndex >= vm.Images.Count)
            {
                return null;
            }

            var current = vm.Images[vm.CurrentIndex];
            if (_spreadMode)
            {
                return _spreadRowOf.TryGetValue(current, out var row) ? _spreads[row] : null;
            }

            return current;
        }

        private void LocateButton_Click(object sender, RoutedEventArgs e)
        {
            _lastUserScroll = DateTime.MinValue;
            ScheduleCenterCurrent(force: true);
        }

        private void ResizeThumb_DragStarted(object sender, DragStartedEventArgs e)
        {
            _dragWidth = _settings?.SidebarWidth ?? DefaultSidebarWidth;
        }

        private void ResizeThumb_DragDelta(object sender, DragDeltaEventArgs e)
        {
            if (_settings == null)
            {
                return;
            }

            _dragWidth = Math.Clamp(_dragWidth + e.HorizontalChange, MinSidebarWidth, MaxSidebarWidth);
            var rounded = Math.Round(_dragWidth);
            if (Math.Abs(rounded - _settings.SidebarWidth) >= 1)
            {
                _settings.SidebarWidth = rounded;
            }
        }

        private void ResizeThumb_DragCompleted(object sender, DragCompletedEventArgs e)
        {
            ScheduleCenterCurrent(force: false);
            ScheduleVisibleThumbnails();
        }

        private void ResizeThumb_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (_settings != null)
            {
                _settings.SidebarWidth = DefaultSidebarWidth;
                ScheduleCenterCurrent(force: false);
            }

            e.Handled = true;
        }

        private void UpdateProgress()
        {
            var vm = _viewModel;
            if (vm == null || (!vm.IsMangaMode && !vm.IsDoublePage) || vm.Images.Count == 0 || vm.CurrentIndex < 0)
            {
                ProgressTrack.Visibility = Visibility.Collapsed;
                return;
            }

            var shown = vm.CurrentIndex + 1;
            if (vm.IsDoublePage && vm.SecondImage != null)
            {
                shown++;
            }

            ProgressScale.ScaleX = Math.Clamp((double)shown / vm.Images.Count, 0, 1);
            ProgressTrack.Visibility = Visibility.Visible;
        }

        private void ScheduleCenterCurrent(bool force)
        {
            if (!force && DateTime.UtcNow - _lastUserScroll < UserScrollGrace)
            {
                Dispatcher.BeginInvoke(UpdateLocateButton, DispatcherPriority.Loaded);
                return;
            }

            if (_centerPending)
            {
                return;
            }

            _centerPending = true;
            Dispatcher.BeginInvoke(() =>
            {
                _centerPending = false;
                CenterCurrent();
            }, DispatcherPriority.Loaded);
        }

        private void CenterCurrent()
        {
            var item = GetCurrentListItem();
            if (!IsVisible || item == null || _scrollViewer == null)
            {
                return;
            }

            ThumbList.ScrollIntoView(item);
            ThumbList.UpdateLayout();
            ScrollContainerToCenter(item);

            Dispatcher.BeginInvoke(() =>
            {
                ScrollContainerToCenter(item);
                UpdateLocateButton();
            }, DispatcherPriority.Loaded);
        }

        private void ScrollContainerToCenter(object item)
        {
            if (_scrollViewer == null ||
                ThumbList.ItemContainerGenerator.ContainerFromItem(item) is not FrameworkElement container ||
                !container.IsVisible)
            {
                return;
            }

            try
            {
                var top = container.TransformToAncestor(_scrollViewer).Transform(new Point(0, 0)).Y;
                var target = _scrollViewer.VerticalOffset + top + container.ActualHeight / 2 - _scrollViewer.ViewportHeight / 2;
                target = Math.Clamp(target, 0, Math.Max(0, _scrollViewer.ExtentHeight - _scrollViewer.ViewportHeight));
                if (Math.Abs(target - _scrollViewer.VerticalOffset) > 0.5)
                {
                    _scrollViewer.ScrollToVerticalOffset(target);
                }
            }
            catch (InvalidOperationException)
            {
            }
        }

        private void UpdateLocateButton()
        {
            var item = GetCurrentListItem();
            if (item == null || _scrollViewer == null)
            {
                LocateButton.IsEnabled = false;
                return;
            }

            var visible = false;
            if (ThumbList.ItemContainerGenerator.ContainerFromItem(item) is FrameworkElement container &&
                container.IsVisible)
            {
                try
                {
                    var bounds = container.TransformToAncestor(_scrollViewer)
                        .TransformBounds(new Rect(new Point(0, 0), container.RenderSize));
                    visible = bounds.Bottom > 0 && bounds.Top < _scrollViewer.ViewportHeight;
                }
                catch (InvalidOperationException)
                {
                }
            }

            LocateButton.IsEnabled = !visible;
        }

        private void ScheduleVisibleThumbnails()
        {
            _visibleTimer.Stop();
            _visibleTimer.Start();
        }

        private void RequestVisibleThumbnails()
        {
            var vm = _viewModel;
            if (!IsVisible || vm == null || _scrollViewer == null || vm.Images.Count == 0)
            {
                return;
            }

            var viewportHeight = _scrollViewer.ViewportHeight;
            var near = new Rect(0, -viewportHeight * 0.5, _scrollViewer.ViewportWidth, viewportHeight * 2);
            var items = new List<(ImageInfo Item, double Top, double Width)>();
            foreach (var tile in FindVisualChildren<SidebarTile>(ThumbList))
            {
                if (tile.Item is not { } info || !tile.IsVisible || tile.RenderSize.Height <= 0)
                {
                    continue;
                }

                try
                {
                    var bounds = tile.TransformToAncestor(_scrollViewer)
                        .TransformBounds(new Rect(new Point(0, 0), tile.RenderSize));
                    if (bounds.IntersectsWith(near))
                    {
                        var order = bounds.Bottom > 0 && bounds.Top < viewportHeight ? bounds.Top : bounds.Top + viewportHeight * 10;
                        items.Add((info, order, bounds.Width));
                    }
                }
                catch (InvalidOperationException)
                {
                }
            }

            if (items.Count == 0)
            {
                return;
            }

            items.Sort((a, b) => a.Top.CompareTo(b.Top));
            vm.PrioritizeThumbnailLoading(items.Select(i => i.Item).ToList());

            if (IsListMode || vm.ShowWaterfallView)
            {
                return;
            }

            var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            vm.RequestWaterfallThumbnails(items
                .Select(i => new WaterfallThumbnailRequest(i.Item, BucketDecodeWidth(i.Width * dpi)))
                .ToList());
        }

        private static int BucketDecodeWidth(double pixels)
        {
            var bucket = (int)Math.Ceiling(pixels / 64.0) * 64;
            return Math.Clamp(bucket, 128, 768);
        }

        private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T found)
                {
                    return found;
                }

                var result = FindVisualChild<T>(child);
                if (result != null)
                {
                    return result;
                }
            }

            return null;
        }

        private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T found)
                {
                    yield return found;
                    continue;
                }

                foreach (var nested in FindVisualChildren<T>(child))
                {
                    yield return nested;
                }
            }
        }

        private static T? FindVisualParent<T>(DependencyObject? child) where T : DependencyObject
        {
            while (child != null)
            {
                if (child is T found)
                {
                    return found;
                }

                child = child is Visual || child is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(child)
                    : LogicalTreeHelper.GetParent(child);
            }

            return null;
        }
    }
}
