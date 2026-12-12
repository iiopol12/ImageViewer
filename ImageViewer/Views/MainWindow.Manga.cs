using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ImageViewer.Controls.Manga;
using ImageViewer.Helpers;
using ImageViewer.Models;
using ImageViewer.ViewModels;

namespace ImageViewer.Views
{
    public partial class MainWindow
    {
        private const double MangaReadingLineRatio = 1.0 / 3.0;

        private const double MangaZoomMin = 0.1;
        private const double MangaZoomMax = 5.0;

        private double _mangaAlignedOffset = double.NaN;

        private int _mangaAlignIndex = -1;

        private bool _mangaAlignPending;

        private bool _mangaNeedsInitialAlign = true;

        private static readonly TimeSpan MangaBadgeHideDelay = TimeSpan.FromMilliseconds(1200);

        private const double MangaAutoScrollSpeedMin = 20;
        private const double MangaAutoScrollSpeedMax = 500;
        private const double MangaAutoScrollSpeedStep = 1.2;

        private DispatcherTimer? _mangaBadgeTimer;
        private bool _mangaBadgeVisible;
        private bool _mangaScrolledSinceBadge;
        private DateTime _mangaBadgeHoldUntilUtc;

        private ObservableCollection<ImageInfo>? _mangaItemsSource;

        private SmoothValueAnimator? _mangaZoomAnimator;
        private MangaZoomAnchor? _mangaZoomAnchor;

        private readonly record struct MangaZoomAnchor(int Index, double RatioX, double RatioY, Point Mouse);
        private bool _mangaItemsResetPending;

        private void InitializeMangaView()
        {
            MangaPagesPanel.AnchorScrolled += MangaPagesPanel_AnchorScrolled;
            MangaPagesPanel.OffsetCompensated += MangaPagesPanel_OffsetCompensated;
            AttachMangaItems(ViewModel.Images);
            Loaded += (_, _) => UpdateMangaPageWidth();
        }

        private ScrollViewer? TryGetMangaScrollViewer() => MangaScrollHost;

        private ScrollViewer MangaScrollViewer => MangaScrollHost;

        private void AttachMangaItems(ObservableCollection<ImageInfo>? images)
        {
            if (_mangaItemsSource != null)
            {
                _mangaItemsSource.CollectionChanged -= MangaItems_CollectionChanged;
            }

            _mangaItemsSource = images;
            if (images != null)
            {
                images.CollectionChanged += MangaItems_CollectionChanged;
            }

            MangaPagesPanel.SetItems((IReadOnlyList<ImageInfo>?)images ?? Array.Empty<ImageInfo>());
            _mangaNeedsInitialAlign = true;
            _mangaAlignedOffset = double.NaN;
            _lastMangaViewportLoadIndex = -1;

            Dispatcher.BeginInvoke(new Action(ApplyPendingMangaInitialAlign), DispatcherPriority.Loaded);
        }

        private void MangaItems_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (_mangaItemsResetPending)
            {
                return;
            }

            _mangaItemsResetPending = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _mangaItemsResetPending = false;
                if (_mangaItemsSource != null)
                {
                    MangaPagesPanel.SetItems(_mangaItemsSource, keepAnchor: true);
                }
            }), DispatcherPriority.Background);
        }

        private void MangaScrollHost_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (e.WidthChanged)
            {
                UpdateMangaPageWidth();
            }
        }

        private void UpdateMangaPageWidth()
        {
            var width = MangaScrollHost.ActualWidth;
            if (width <= 0 && MangaScrollHost.Parent is FrameworkElement host)
            {
                width = host.ActualWidth;
            }

            if (width <= 0)
            {
                return;
            }

            var gap = Math.Max(0, ViewModel.Settings.MangaGap);
            var available = Math.Max(80, width - SystemParameters.VerticalScrollBarWidth - gap * 2);
            var percent = Math.Clamp(ViewModel.Settings.MangaPageWidthPercent, 50, 100) / 100.0;
            var zoom = Math.Clamp(ViewModel.MangaZoomLevel, MangaZoomMin, MangaZoomMax);

            MangaPagesPanel.Gap = gap;
            MangaPagesPanel.PageWidth = available * percent * zoom;
            MangaPagesPanel.DiscardZoomAnchor();

            var dpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            var decodeWidth = MainViewModel.ToMangaDecodeWidth(MangaPagesPanel.PageWidth * dpiScale);
            if (ViewModel.SetMangaDecodeWidth(decodeWidth) && ViewModel.IsMangaMode)
            {
                _lastMangaViewportLoadIndex = -1;
                ScheduleMangaViewportImageRequest(MangaScrollHost);
            }
        }

        private void RequestAlignMangaPage(int index, double ratio)
        {
            _mangaNeedsInitialAlign = false;
            ratio = Math.Clamp(ratio, 0, 1);
            var lineRatio = ratio > 0 ? MangaReadingLineRatio : 0;
            if (!MangaPagesPanel.ScrollToAnchor(index, ratio, lineRatio))
            {
                return;
            }

            _mangaAlignIndex = index;
            _mangaAlignPending = true;
            _mangaSmoothScroll?.Stop();
            ViewModel.RequestMangaViewportImages(index);
        }

        private void ApplyPendingMangaInitialAlign()
        {
            if (!_mangaNeedsInitialAlign ||
                !ViewModel.IsMangaMode ||
                ViewModel.ShowWaterfallView ||
                ViewModel.CurrentIndex < 0 ||
                ViewModel.CurrentIndex >= MangaPagesPanel.Count)
            {
                return;
            }

            RequestAlignMangaPage(ViewModel.CurrentIndex, ViewModel.TakeMangaReadingRatio(ViewModel.CurrentIndex));
        }

        private void MangaPagesPanel_AnchorScrolled(object? sender, double offset)
        {
            _mangaAlignedOffset = offset;
            _mangaAlignPending = false;
            ScheduleMangaViewportImageRequest(MangaScrollHost);
        }

        private void MangaPagesPanel_OffsetCompensated(double oldOffset, double newOffset)
        {
            if (!double.IsNaN(_mangaAlignedOffset) && Math.Abs(oldOffset - _mangaAlignedOffset) < 1)
            {
                _mangaAlignedOffset = newOffset;
            }
        }

        private (int Index, double Ratio)? GetMangaReadingAnchor(ScrollViewer scrollViewer)
        {
            var panel = MangaPagesPanel;
            if (!panel.IsLayoutValid || panel.Count == 0)
            {
                return null;
            }

            var line = scrollViewer.VerticalOffset + GetMangaViewportHeight(scrollViewer) * MangaReadingLineRatio;
            var (index, ratio) = panel.LocateY(line);
            if (index < 0)
            {
                return null;
            }

            if (ratio > 1 && index + 1 < panel.Count)
            {
                return (index + 1, 0);
            }

            return (index, Math.Clamp(ratio, 0, 1));
        }

        private void UpdateMangaReadingPage(ScrollViewer scrollViewer)
        {
            if (!ViewModel.IsMangaMode || ViewModel.ShowWaterfallView || ViewModel.Images.Count == 0 ||
                _mangaAlignPending)
            {
                return;
            }

            if (!double.IsNaN(_mangaAlignedOffset))
            {
                if (Math.Abs(scrollViewer.VerticalOffset - _mangaAlignedOffset) < 1)
                {
                    return;
                }

                _mangaAlignedOffset = double.NaN;
            }

            if (GetMangaReadingAnchor(scrollViewer) is { } anchor)
            {
                ViewModel.SetMangaReadingPosition(anchor.Index, anchor.Ratio);
            }
        }

        private static double GetMangaViewportHeight(ScrollViewer scrollViewer)
        {
            if (scrollViewer.ViewportHeight > 0)
            {
                return scrollViewer.ViewportHeight;
            }

            return scrollViewer.ActualHeight > 0 ? scrollViewer.ActualHeight : 800;
        }

        private void MangaScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (!ReferenceEquals(e.OriginalSource, MangaScrollHost))
            {
                return;
            }

            if (e.VerticalChange != 0 || e.ViewportHeightChange != 0)
            {
                MangaPagesPanel.OnViewportChanged();
            }

            if (e.VerticalChange != 0)
            {
                _mangaScrolledSinceBadge = true;
            }

            if (!ViewModel.IsMangaMode || ViewModel.Images.Count == 0)
            {
                return;
            }

            ViewModel.ScrollOffset = MangaScrollHost.VerticalOffset;
            ScheduleMangaViewportImageRequest(MangaScrollHost);
        }

        private void ScheduleMangaViewportImageRequest(ScrollViewer scrollViewer)
        {
            if (_mangaViewportLoadPending)
            {
                return;
            }

            _mangaViewportLoadPending = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _mangaViewportLoadPending = false;
                UpdateMangaReadingPage(scrollViewer);
                RequestMangaViewportImagesForScroll(scrollViewer);
                if (_mangaScrolledSinceBadge)
                {
                    _mangaScrolledSinceBadge = false;
                    ShowMangaPageNumberBadge();
                }
            }), DispatcherPriority.Background);
        }

        private void RequestMangaViewportImagesForScroll(ScrollViewer scrollViewer)
        {
            if (!ViewModel.IsMangaMode || ViewModel.ShowWaterfallView || ViewModel.Images.Count == 0)
            {
                return;
            }

            if (_mangaAlignPending)
            {
                ViewModel.RequestMangaViewportImages(_mangaAlignIndex);
                return;
            }

            var visibleIndexes = GetVisibleMangaIndexes(scrollViewer);
            if (visibleIndexes.Count == 0)
            {
                var current = Math.Clamp(ViewModel.CurrentIndex, 0, ViewModel.Images.Count - 1);
                if (current != _lastMangaViewportLoadIndex)
                {
                    _lastMangaViewportLoadIndex = current;
                    ViewModel.RequestMangaViewportImages(current);
                }

                return;
            }

            var centerVisibleIndex = visibleIndexes[visibleIndexes.Count / 2];
            if (Math.Abs(centerVisibleIndex - _lastMangaViewportLoadIndex) < MangaViewportLoadIndexThreshold &&
                visibleIndexes.All(index => index < ViewModel.Images.Count && ViewModel.IsMangaPageReady(ViewModel.Images[index])))
            {
                return;
            }

            _lastMangaViewportLoadIndex = centerVisibleIndex;
            ViewModel.RequestMangaVisibleImages(visibleIndexes);
        }

        private IReadOnlyList<int> GetVisibleMangaIndexes(ScrollViewer scrollViewer)
        {
            var panel = MangaPagesPanel;
            if (!panel.IsLayoutValid || panel.Count == 0)
            {
                return Array.Empty<int>();
            }

            var top = scrollViewer.VerticalOffset;
            return panel.GetIndexesInRange(top, top + GetMangaViewportHeight(scrollViewer));
        }

        private double? GetMangaPageTopInViewport(ScrollViewer scrollViewer, int index)
        {
            var panel = MangaPagesPanel;
            if (!panel.IsLayoutValid || index < 0 || index >= panel.Count)
            {
                return null;
            }

            return panel.GetPageTop(index) - scrollViewer.VerticalOffset;
        }

        private void GoToMangaPage(int index)
        {
            if (ViewModel.Images.Count == 0)
            {
                return;
            }

            index = Math.Clamp(index, 0, ViewModel.Images.Count - 1);
            PauseMangaAutoScrollForUserInteraction();
            if (index == ViewModel.CurrentIndex)
            {
                RequestAlignMangaPage(index, 0);
            }
            else
            {
                ViewModel.CurrentIndex = index;
            }
        }

        private void GoMangaPage(int direction)
        {
            var count = ViewModel.Images.Count;
            if (count == 0)
            {
                return;
            }

            var current = Math.Clamp(ViewModel.CurrentIndex, 0, count - 1);
            if (direction > 0)
            {
                if (current >= count - 1)
                {
                    ScrollMangaByScreen(1);
                    return;
                }

                GoToMangaPage(current + 1);
                return;
            }

            const double pageTopTolerance = 8;
            if (GetMangaPageTopInViewport(MangaScrollHost, current) is { } top && top < -pageTopTolerance)
            {
                GoToMangaPage(current);
                return;
            }

            GoToMangaPage(current - 1);
        }

        private void ScrollMangaByScreen(int direction)
        {
            var scrollViewer = MangaScrollHost;
            if (!scrollViewer.IsLoaded || !scrollViewer.IsVisible)
            {
                return;
            }

            PauseMangaAutoScrollForUserInteraction();
            ScrollMangaBy(Math.Sign(direction) * GetMangaViewportHeight(scrollViewer) * 0.9);
        }

        private void ScrollMangaBy(double distance)
        {
            var scrollViewer = MangaScrollHost;
            var settings = ViewModel.Settings;
            if (settings.SmoothScrollEnabled)
            {
                _mangaSmoothScroll ??= new SmoothScrollHelper(TryGetMangaScrollViewer);
                _mangaSmoothScroll.Mode = settings.SmoothScrollMode;
                _mangaSmoothScroll.DurationMs = settings.SmoothScrollDurationMs;
                _mangaSmoothScroll.ScrollBy(distance);
                return;
            }

            var targetOffset = Math.Clamp(scrollViewer.VerticalOffset + distance, 0, scrollViewer.ScrollableHeight);
            scrollViewer.ScrollToVerticalOffset(targetOffset);
        }

        private bool TryHandleMangaPageKey(Key key, ModifierKeys modifiers)
        {
            if (!ViewModel.IsMangaMode || ViewModel.ShowWaterfallView || ViewModel.Images.Count == 0)
            {
                return false;
            }

            if (modifiers == ModifierKeys.Shift)
            {
                if (key == Key.Space)
                {
                    ScrollMangaByScreen(-1);
                    return true;
                }

                return false;
            }

            if (modifiers != ModifierKeys.None)
            {
                return false;
            }

            if (ViewModel.IsMangaAutoScrollActive && key is Key.Up or Key.Down)
            {
                AdjustMangaAutoScrollSpeed(key == Key.Down ? 1 : -1);
                return true;
            }

            switch (key)
            {
                case Key.Space:
                case Key.PageDown:
                    ScrollMangaByScreen(1);
                    return true;
                case Key.PageUp:
                    ScrollMangaByScreen(-1);
                    return true;
                case Key.Right:
                case Key.D:
                    GoMangaPage(1);
                    return true;
                case Key.Left:
                case Key.A:
                    GoMangaPage(-1);
                    return true;
                case Key.Home:
                    GoToMangaPage(0);
                    return true;
                case Key.End:
                    GoToMangaPage(ViewModel.Images.Count - 1);
                    return true;
            }

            return false;
        }

        private void ShowMangaPageNumberBadge()
        {
            var count = ViewModel.Images.Count;
            if (!ViewModel.IsMangaMode || ViewModel.ShowWaterfallView || count == 0 || ViewModel.CurrentIndex < 0)
            {
                return;
            }

            if (ViewModel.IsMangaAutoScrollActive || DateTime.UtcNow < _mangaBadgeHoldUntilUtc)
            {
                return;
            }

            ShowMangaBadge($"{ViewModel.CurrentIndex + 1} / {count}");
        }

        private void ShowMangaBadge(string text)
        {
            MangaPageBadgeText.Text = text;
            if (!_mangaBadgeVisible)
            {
                _mangaBadgeVisible = true;
                MangaPageBadge.BeginAnimation(OpacityProperty,
                    new System.Windows.Media.Animation.DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
            }

            if (_mangaBadgeTimer == null)
            {
                _mangaBadgeTimer = new DispatcherTimer { Interval = MangaBadgeHideDelay };
                _mangaBadgeTimer.Tick += (_, _) =>
                {
                    _mangaBadgeTimer.Stop();
                    _mangaBadgeVisible = false;
                    MangaPageBadge.BeginAnimation(OpacityProperty,
                        new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromMilliseconds(300)));
                };
            }

            _mangaBadgeTimer.Stop();
            _mangaBadgeTimer.Start();
        }

        private void AdjustMangaAutoScrollSpeed(int direction)
        {
            var settings = ViewModel.Settings;
            var speed = Math.Clamp(settings.MangaAutoScrollSpeed, MangaAutoScrollSpeedMin, MangaAutoScrollSpeedMax);
            speed = direction > 0 ? speed * MangaAutoScrollSpeedStep : speed / MangaAutoScrollSpeedStep;
            speed = Math.Round(Math.Clamp(speed, MangaAutoScrollSpeedMin, MangaAutoScrollSpeedMax));
            settings.MangaAutoScrollSpeed = speed;
            ShowMangaAutoScrollSpeed();
        }

        private void ShowMangaAutoScrollSpeed()
        {
            var speed = Math.Round(Math.Clamp(ViewModel.Settings.MangaAutoScrollSpeed, MangaAutoScrollSpeedMin, MangaAutoScrollSpeedMax));
            ShowMangaBadge($"自動捲動 {speed:0} px/s（↑↓ 調整）");
            _mangaBadgeHoldUntilUtc = DateTime.UtcNow + MangaBadgeHideDelay;
            ViewModel.StatusMessage = $"漫畫自動捲動速度：{speed:0} px/s";
        }

        private void HandleMangaZoomWithMouseWheel(MouseWheelEventArgs e)
        {
            const double ZoomStepPerNotch = 0.1;
            if (ViewModel.Images.Count == 0 || e.Delta == 0)
            {
                return;
            }

            CaptureMangaZoomAnchor(e.GetPosition(MangaScrollHost));

            var notches = e.Delta / (double)Mouse.MouseWheelDeltaForOneLine;
            var isFine = Math.Abs(e.Delta) < Mouse.MouseWheelDeltaForOneLine;
            var factor = isFine ? 1 + ZoomStepPerNotch * notches : 1 + ZoomStepPerNotch * Math.Sign(e.Delta);

            var settings = ViewModel.Settings;
            if (!settings.SmoothScrollEnabled)
            {
                _mangaZoomAnimator?.Stop();
                var current = ViewModel.MangaZoomLevel;
                var newZoom = Math.Clamp(current * factor, MangaZoomMin, MangaZoomMax);
                if (Math.Abs(newZoom - current) >= 0.001)
                {
                    ApplyMangaZoomAtAnchor(newZoom);
                }

                return;
            }

            _mangaZoomAnimator ??= new SmoothValueAnimator(
                () => ViewModel.MangaZoomLevel,
                ApplyMangaZoomAtAnchor,
                () => (MangaZoomMin, MangaZoomMax),
                externalChangeTolerance: 0.0005);
            _mangaZoomAnimator.Mode = settings.SmoothScrollMode;
            _mangaZoomAnimator.DurationMs = settings.SmoothScrollDurationMs;

            var baseZoom = _mangaZoomAnimator.Target;
            var target = Math.Clamp(baseZoom * factor, MangaZoomMin, MangaZoomMax);
            if (Math.Abs(target - baseZoom) < 0.0001)
            {
                return;
            }

            if (isFine)
            {
                _mangaZoomAnimator.JumpBy(target - baseZoom);
            }
            else
            {
                _mangaZoomAnimator.AnimateTo(target);
            }
        }

        private void CaptureMangaZoomAnchor(Point mouse)
        {
            if (_mangaZoomAnimator is { IsRunning: true } && _mangaZoomAnchor is { } previous &&
                Math.Abs(previous.Mouse.X - mouse.X) < 2 && Math.Abs(previous.Mouse.Y - mouse.Y) < 2)
            {
                return;
            }

            var scrollViewer = MangaScrollHost;
            var panel = MangaPagesPanel;
            if (!panel.IsLayoutValid || panel.Count == 0 || panel.PageWidth <= 0)
            {
                if (_mangaZoomAnimator is not { IsRunning: true })
                {
                    _mangaZoomAnchor = null;
                }

                return;
            }

            var (index, ratioY) = panel.LocateY(scrollViewer.VerticalOffset + mouse.Y);
            var ratioX = (scrollViewer.HorizontalOffset + mouse.X - panel.PageLeft) / panel.PageWidth;
            _mangaZoomAnchor = new MangaZoomAnchor(index, ratioX, ratioY, mouse);
        }

        private void ApplyMangaZoomAtAnchor(double zoom)
        {
            if (!ViewModel.IsMangaMode || ViewModel.ShowWaterfallView)
            {
                _mangaZoomAnimator?.Stop();
                return;
            }

            if (_mangaZoomAnchor is { } anchor)
            {
                MangaPagesPanel.SetZoomAnchor(anchor.Index, anchor.RatioX, anchor.RatioY, anchor.Mouse.X, anchor.Mouse.Y);
            }

            _isManualZooming = true;
            try
            {
                ViewModel.MangaZoomLevel = zoom;
            }
            finally
            {
                _isManualZooming = false;
            }
        }

        private void OnMangaZoomLevelChanged()
        {
            var scrollViewer = MangaScrollHost;
            var panel = MangaPagesPanel;
            if (!_isManualZooming &&
                ViewModel.IsMangaMode && !ViewModel.ShowWaterfallView &&
                panel.PageWidth > 0 &&
                GetMangaReadingAnchor(scrollViewer) is { } anchor)
            {
                var viewportHeight = GetMangaViewportHeight(scrollViewer);
                var viewportWidth = scrollViewer.ViewportWidth > 0 ? scrollViewer.ViewportWidth : scrollViewer.ActualWidth;
                var ratioX = (scrollViewer.HorizontalOffset + viewportWidth / 2 - panel.PageLeft) / panel.PageWidth;
                panel.SetZoomAnchor(anchor.Index, ratioX, anchor.Ratio, viewportWidth / 2, viewportHeight * MangaReadingLineRatio);
            }

            UpdateMangaPageWidth();
        }

        private void MangaScrollViewer_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            DependencyObject? current = e.OriginalSource as DependencyObject;
            while (current != null && current is not MangaPageView && !ReferenceEquals(current, MangaScrollHost))
            {
                current = current is Visual or System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }

            if (current is MangaPageView page && page.Item != null)
            {
                WaterfallItem_Click(page, e);
            }
        }

    }
}
