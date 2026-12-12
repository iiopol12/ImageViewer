using CommunityToolkit.Mvvm.ComponentModel;
using ImageViewer.Helpers;
using ImageViewer.Models;
using ImageViewer.Services;
using ImageViewer.ViewModels;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ImageViewer.Views
{
    public partial class MainWindow : Window
    {

        private MainViewModel ViewModel => (MainViewModel)DataContext;

        private const int FolderSwitchMaxVisibleItems = 7;
        private readonly ObservableCollection<FolderSwitchEntry> _folderSwitchVisibleEntries = new();
        private List<FolderSwitchEntry> _folderSwitchEntries = new();
        private string _folderSwitchBaseDirectory = string.Empty;
        private int _folderSwitchSelectedIndex;
        private int _folderSwitchWindowStart;
        private bool _isFolderSwitchOpen;
        private bool _isFolderSwitchCommitInProgress;
        private readonly ImageService _folderSwitchImageService = new();
        private readonly ImageService _batchPrintImageService = new();
        private CancellationTokenSource? _folderSwitchThumbnailCts;
        private string? _externalOpenInProgressPath;
        private string? _pendingExternalOpenPath;

        private bool _isManualZooming;

        private const double ImageZoomMin = 0.1;
        private const double ImageZoomMax = 10.0;
        private SmoothScrollHelper? _mangaSmoothScroll;
        private SmoothScrollHelper? _waterfallSmoothScroll;
        private SmoothValueAnimator? _imageZoomAnimator;
        private Point _zoomAnchorViewport;
        private Point _zoomAnchorContent;

        private Point _lastMousePosition;
        private bool _isDragging;
        private const double MangaDragThreshold = 6;
        private bool _isMangaDragPending;
        private bool _isMangaDragging;
        private Point _mangaDragStartPoint;
        private double _mangaDragStartOffset;
        private const int MangaViewportLoadIndexThreshold = 1;
        private int _lastMangaViewportLoadIndex = -1;
        private bool _mangaViewportLoadPending;
        private bool _fitToWindowUpdatePending;
        private bool _pdfRenderTargetUpdatePending;

        private Point _dragStartMousePosition;
        private bool _isDraggingMaximizedWindow;
        private bool _isNormalWindowDragging;

        private WindowState _previousWindowState;
        private WindowStyle _previousWindowStyle;
        private ResizeMode _previousResizeMode;
        private bool _previousShowStatusBar;
        private bool _previousShowSidebar;

        private double _previousLeft;
        private double _previousTop;
        private double _previousWidth;
        private double _previousHeight;
        private bool _previousTopmost;
        private bool _hasRestoredWindowPlacement;

        private readonly DispatcherTimer _cursorHideTimer;
        private readonly DispatcherTimer _mangaAutoScrollTimer;
        private readonly DispatcherTimer _mangaMiddleAutoScrollTimer;
        private readonly DispatcherTimer _thumbnailPriorityTimer;
        private System.Windows.Controls.ListBox? _pendingThumbnailPriorityList;
        private bool _isCursorHidden;
        private readonly TimeSpan _cursorHideDelay = TimeSpan.FromSeconds(3);
        private DateTime _lastMangaAutoScrollTickUtc;
        private DateTime _lastMangaMiddleAutoScrollTickUtc;
        private bool _isMangaMiddleAutoScrolling;
        private Point _mangaMiddleAutoScrollAnchor;
        private const double MangaMiddleAutoScrollDeadZone = 12;
        private const double MangaMiddleAutoScrollSpeedFactor = 8;
        private const double MangaMiddleAutoScrollMaxSpeed = 1800;
        private bool _isApplyingEnglishInputMode;

        private const int WM_NCHITTEST = 0x0084;
        private const int WM_SIZING = 0x0214;
        private const int WM_ENTERSIZEMOVE = 0x0231;
        private const int WM_EXITSIZEMOVE = 0x0232;
        private const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;

        private const int WMSZ_LEFT = 1;
        private const int WMSZ_RIGHT = 2;
        private const int WMSZ_TOP = 3;
        private const int WMSZ_TOPLEFT = 4;
        private const int WMSZ_TOPRIGHT = 5;
        private const int WMSZ_BOTTOM = 6;
        private const int WMSZ_BOTTOMLEFT = 7;
        private const int WMSZ_BOTTOMRIGHT = 8;

        private bool _isInSizeMove;
        private bool _isResizeFreezeActive;
        private bool _isResizeFreezePending;
        private int _resizeSizingEdge;
        private double _resizeFreezeDipWidth;
        private double _resizeFreezeDipHeight;
        private RenderTargetBitmap? _resizePreparedSnapshot;
        private Storyboard? _resizeFreezeStoryboard;
        private Visibility _mainLayoutVisibilityBeforeResize = Visibility.Visible;

        private const double FullScreenBarTriggerZone = 60;
        private bool _isFullScreenBarVisible;
        private readonly DispatcherTimer _fullScreenBarHideTimer;

        public MainWindow()
        {
            StartupTrace.Log("MainWindow 建構開始");
            DataContextChanged += TraceFirstDataContext;
            InitializeComponent();
            StartupTrace.Log("MainWindow.InitializeComponent 完成（XAML 與 ViewModel）");
            ApplyWindowChrome();
            StartupAssets.ApplyTitleIcon(TitleIcon);

            FolderSwitchListBox.ItemsSource = _folderSwitchVisibleEntries;

            ViewModel.PropertyChanged += ViewModel_PropertyChanged;
            ViewModel.Settings.PropertyChanged += Settings_PropertyChanged;
            InitializeMangaView();
            Effects.SharpenEffect.ShaderFailed += SharpenEffect_ShaderFailed;
            ViewModel.BatchPrintRequested += ViewModel_BatchPrintRequested;
            ViewModel.BatchRenameRequested += ViewModel_BatchRenameRequested;
            ViewModel.BatchZipRequested += ViewModel_BatchZipRequested;
            _cursorHideTimer = new DispatcherTimer
            {
                Interval = _cursorHideDelay
            };
            _cursorHideTimer.Tick += CursorHideTimer_Tick;
            _mangaAutoScrollTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(16)
            };
            _mangaAutoScrollTimer.Tick += MangaAutoScrollTimer_Tick;
            _mangaMiddleAutoScrollTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(16)
            };
            _mangaMiddleAutoScrollTimer.Tick += MangaMiddleAutoScrollTimer_Tick;
            _thumbnailPriorityTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(120)
            };
            _thumbnailPriorityTimer.Tick += (_, _) =>
            {
                _thumbnailPriorityTimer.Stop();
                var listBox = _pendingThumbnailPriorityList;
                _pendingThumbnailPriorityList = null;
                if (listBox != null)
                {
                    PrioritizeVisibleThumbnails(listBox);
                }
            };
            _fullScreenBarHideTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            _fullScreenBarHideTimer.Tick += FullScreenBarHideTimer_Tick;

            RestoreWindowPlacement();
            _hasRestoredWindowPlacement = true;

            ContentRendered += (s, e) =>
            {
                StartupTrace.Log("ContentRendered（第一格已繪製）");
                if (Opacity < 1)
                {
                    FadeInWindow();
                }

                RevealImageAfterStartupLayout();
            };
        }

        private static readonly TimeSpan StartupMaxWaitForImage = TimeSpan.FromMilliseconds(800);
        private static readonly TimeSpan StartupRevealSafetyTimeout = TimeSpan.FromSeconds(3);

        private bool _isStartupRevealPending;
        private bool _startupWaitForImage;
        private bool _isWindowCloaked;
        private int _startupTraceFrames;

        internal void PrepareStartupReveal(bool waitForImage)
        {
            _isStartupRevealPending = true;
            _startupWaitForImage = waitForImage;
            if (StartupTrace.IsActive)
            {
                CompositionTarget.Rendering += TraceStartupFrame;
            }

            var safety = new DispatcherTimer { Interval = StartupRevealSafetyTimeout };
            safety.Tick += (_, _) =>
            {
                safety.Stop();
                FinishStartupReveal("保險計時器");
            };
            safety.Start();
        }

        private async void RevealImageAfterStartupLayout()
        {
            if (!_isStartupRevealPending)
            {
                return;
            }

            if (ViewModel.DisplayImage != null || !_startupWaitForImage)
            {
                FinishStartupReveal(ViewModel.DisplayImage != null ? "首格已含圖片" : "未帶檔案");
                return;
            }

            if (_startupWaitForImage && ViewModel.DisplayImage == null)
            {
                await Task.WhenAny(WaitForFirstDisplayImageAsync(), Task.Delay(StartupMaxWaitForImage));
            }

            ApplyFitToWindowNow();

            await WaitForNextFrameAsync();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            FinishStartupReveal(ViewModel.DisplayImage != null ? "圖片已繪製" : "等待圖片逾時");
        }

        private void FinishStartupReveal(string reason)
        {
            if (!_isStartupRevealPending)
            {
                return;
            }

            _isStartupRevealPending = false;
            SetWindowCloaked(false);
            RenderWarmup.Stop();
            StartupTrace.Log($"顯示視窗（{reason}）zoom={ViewModel.ZoomLevel:F4} 檢視區={ImageScrollViewer.ActualWidth:F0}x{ImageScrollViewer.ActualHeight:F0} 有圖={(ViewModel.DisplayImage != null)}");
        }

        private Task WaitForNextFrameAsync()
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            EventHandler? handler = null;
            handler = (_, _) =>
            {
                CompositionTarget.Rendering -= handler;
                tcs.TrySetResult();
            };
            CompositionTarget.Rendering += handler;
            return tcs.Task;
        }

        private void SetWindowCloaked(bool cloaked)
        {
            if (_isWindowCloaked == cloaked)
            {
                return;
            }

            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            int value = cloaked ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, DWMWA_CLOAK, ref value, sizeof(int)) == 0)
            {
                _isWindowCloaked = cloaked;
            }
        }

        private const int DWMWA_CLOAK = 13;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        private void TraceStartupFrame(object? sender, EventArgs e)
        {
            if (!StartupTrace.IsActive || ++_startupTraceFrames > 60)
            {
                CompositionTarget.Rendering -= TraceStartupFrame;
                return;
            }

            StartupTrace.Log(
                $"影格 {_startupTraceFrames}: 視窗={WindowState} {ActualWidth:F0}x{ActualHeight:F0} " +
                $"檢視區={ImageScrollViewer.ActualWidth:F0}x{ImageScrollViewer.ActualHeight:F0} " +
                $"zoom={ViewModel.ZoomLevel:F4} 隱藏中={_isWindowCloaked} 有圖={(ViewModel.DisplayImage != null)}");
        }

        internal Task LoadStartupFileAsync(string filePath)
        {
            return LoadExternalFileAsync(filePath);
        }

        internal async Task LoadExternalFileAsync(string filePath, bool bringToFront = true)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                if (bringToFront) BringToFront();
                return;
            }

            var normalizedPath = Path.GetFullPath(filePath);
            if (bringToFront) BringToFront();

            if (_externalOpenInProgressPath != null)
            {
                if (!string.Equals(_externalOpenInProgressPath, normalizedPath, StringComparison.OrdinalIgnoreCase))
                {
                    _pendingExternalOpenPath = normalizedPath;
                }
                return;
            }

            var nextPath = normalizedPath;
            try
            {
                while (nextPath != null)
                {
                    _externalOpenInProgressPath = nextPath;
                    if (!IsShowingFile(nextPath))
                    {
                        await ViewModel.LoadImageFromPath(nextPath);
                    }

                    nextPath = _pendingExternalOpenPath;
                    _pendingExternalOpenPath = null;
                }
            }
            finally
            {
                _externalOpenInProgressPath = null;
                _pendingExternalOpenPath = null;
            }
        }

        internal Task WaitForFirstDisplayImageAsync()
        {
            if (ViewModel.DisplayImage != null)
            {
                return Task.CompletedTask;
            }

            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            PropertyChangedEventHandler? handler = null;
            handler = (_, e) =>
            {
                if (e.PropertyName == nameof(MainViewModel.DisplayImage) && ViewModel.DisplayImage != null)
                {
                    ViewModel.PropertyChanged -= handler;
                    tcs.TrySetResult();
                }
            };
            ViewModel.PropertyChanged += handler;
            return tcs.Task;
        }

        private bool IsShowingFile(string normalizedPath)
        {
            var currentPath = ViewModel.CurrentImage?.FilePath;
            return !string.IsNullOrWhiteSpace(currentPath) &&
                   string.Equals(Path.GetFullPath(currentPath), normalizedPath, StringComparison.OrdinalIgnoreCase);
        }

        internal void BringToFront()
        {
            if (!IsVisible)
            {
                Show();
            }

            var hwnd = new WindowInteropHelper(this).Handle;
            if (WindowState == WindowState.Minimized)
            {
                if (hwnd != IntPtr.Zero)
                {
                    ShowWindow(hwnd, SW_RESTORE);
                }
                else
                {
                    WindowState = WindowState.Normal;
                }
            }

            Activate();
            if (hwnd != IntPtr.Zero)
            {
                SetForegroundWindow(hwnd);
            }
        }

        private const int SW_RESTORE = 9;

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        private void TraceXamlSection(object? sender, EventArgs e)
        {
            if (!StartupTrace.IsActive)
            {
                return;
            }

            var name = sender switch
            {
                FrameworkElement element => string.IsNullOrEmpty(element.Name) ? element.Uid : element.Name,
                FrameworkContentElement contentElement => contentElement.Name,
                _ => sender?.GetType().Name
            };
            StartupTrace.Log($"XAML 區塊建立完成：{name}");
        }

        private void ApplyWindowChrome()
        {
            StartupTrace.Log("WindowChrome 設定開始");
            System.Windows.Shell.WindowChrome.SetWindowChrome(this, new System.Windows.Shell.WindowChrome
            {
                CaptionHeight = 40,
                ResizeBorderThickness = new Thickness(8),
                GlassFrameThickness = new Thickness(0),
                CornerRadius = new CornerRadius(0),
                UseAeroCaptionButtons = false
            });
            StartupTrace.Log("WindowChrome 設定完成");
        }

        private void TraceFirstDataContext(object sender, DependencyPropertyChangedEventArgs e)
        {
            DataContextChanged -= TraceFirstDataContext;
            StartupTrace.Log("XAML：DataContext 已設定");
        }

        private readonly HashSet<int> _tracedStartupMessages = new();

        private void TraceStartupWindowMessage(int msg)
        {
            if (!StartupTrace.IsActive)
            {
                return;
            }

            string? name = msg switch
            {
                0x0005 => "WM_SIZE",
                0x0006 => "WM_ACTIVATE",
                0x000F => "WM_PAINT",
                0x0014 => "WM_ERASEBKGND",
                0x0018 => "WM_SHOWWINDOW",
                0x001C => "WM_ACTIVATEAPP",
                0x0046 => "WM_WINDOWPOSCHANGING",
                0x0047 => "WM_WINDOWPOSCHANGED",
                0x0083 => "WM_NCCALCSIZE",
                0x0085 => "WM_NCPAINT",
                0x0086 => "WM_NCACTIVATE",
                0x0007 => "WM_SETFOCUS",
                0x031E => "WM_DWMCOMPOSITIONCHANGED",
                0x02E0 => "WM_DPICHANGED",
                _ => null
            };

            if (name != null && _tracedStartupMessages.Add(msg))
            {
                StartupTrace.Log($"視窗訊息（第一次）：{name}");
            }
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);

            StartupTrace.Log("OnSourceInitialized（視窗控制代碼已建立）");
            if (_isStartupRevealPending)
            {
                SetWindowCloaked(true);
            }

            if (!_hasRestoredWindowPlacement)
            {
                RestoreWindowPlacement();
                _hasRestoredWindowPlacement = true;
            }

            if (PresentationSource.FromVisual(this) is HwndSource source)
            {
                source.AddHook(WindowProc);
            }

            StartupTrace.Log("OnSourceInitialized 結束");

        }
        private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            TraceStartupWindowMessage(msg);

            switch (msg)
            {
                case WM_NCHITTEST:
                    {
                        var hitResult = HitTestResize(lParam);
                        if (hitResult != IntPtr.Zero)
                        {
                            handled = true;
                            return hitResult;
                        }
                        break;
                    }
                case WM_ENTERSIZEMOVE:
                    _isInSizeMove = true;
                    _resizeSizingEdge = 0;
                    _resizePreparedSnapshot = null;
                    _isResizeFreezeActive = false;
                    _isResizeFreezePending = false;
                    Dispatcher.BeginInvoke(DispatcherPriority.Render, PrepareResizeFreezeSnapshot);
                    break;
                case WM_SIZING:
                    if (_isInSizeMove)
                    {
                        _resizeSizingEdge = wParam.ToInt32();
                        if (!_isResizeFreezeActive && !_isResizeFreezePending)
                        {
                            _isResizeFreezePending = true;
                            Dispatcher.BeginInvoke(DispatcherPriority.Render, BeginResizeFreezeIfEnabled);
                        }
                    }
                    break;
                case WM_EXITSIZEMOVE:
                    _isInSizeMove = false;
                    Dispatcher.BeginInvoke(DispatcherPriority.Render, EndResizeFreezeIfNeeded);
                    break;
            }
            return IntPtr.Zero;
        }

        private IntPtr HitTestResize(IntPtr lParam)
        {
            var mousePos = GetMousePosition(lParam);
            var pos = PointFromScreen(mousePos);
            double border = SystemParameters.WindowResizeBorderThickness.Left;
            double width = ActualWidth;
            double height = ActualHeight;

            bool onLeft = pos.X >= 0 && pos.X <= border;
            bool onRight = pos.X >= width - border && pos.X <= width;
            bool onTop = pos.Y >= 0 && pos.Y <= border;
            bool onBottom = pos.Y >= height - border && pos.Y <= height;

            if (onLeft && onTop) return new IntPtr(HTTOPLEFT);
            if (onRight && onTop) return new IntPtr(HTTOPRIGHT);
            if (onLeft && onBottom) return new IntPtr(HTBOTTOMLEFT);
            if (onRight && onBottom) return new IntPtr(HTBOTTOMRIGHT);
            if (onLeft) return new IntPtr(HTLEFT);
            if (onRight) return new IntPtr(HTRIGHT);
            if (onTop) return new IntPtr(HTTOP);
            if (onBottom) return new IntPtr(HTBOTTOM);

            return IntPtr.Zero;
        }

        private static Point GetMousePosition(IntPtr lParam)
        {
            int x = unchecked((short)((long)lParam & 0xFFFF));
            int y = unchecked((short)(((long)lParam >> 16) & 0xFFFF));
            return new Point(x, y);
        }

        private bool IsResizeFreezeEnabled()
        {
            try
            {
                return ViewModel?.Settings?.FreezeDuringResize ?? true;
            }
            catch
            {
                return true;
            }
        }

        private void PrepareResizeFreezeSnapshot()
        {
            if (!_isInSizeMove || _isResizeFreezeActive || !IsResizeFreezeEnabled())
            {
                return;
            }

            if (_resizePreparedSnapshot != null)
            {
                return;
            }

            CaptureResizeFreezeSnapshot();
        }

        private void BeginResizeFreezeIfEnabled()
        {
            _isResizeFreezePending = false;

            if (!_isInSizeMove || _isResizeFreezeActive || !IsResizeFreezeEnabled())
            {
                return;
            }

            if (_resizePreparedSnapshot == null)
            {
                CaptureResizeFreezeSnapshot();
                if (_resizePreparedSnapshot == null)
                {
                    return;
                }
            }

            StopResizeFreezeStoryboard();

            _isResizeFreezeActive = true;

            _mainLayoutVisibilityBeforeResize = MainLayout.Visibility;
            MainLayout.Visibility = Visibility.Collapsed;

            ResizeFreezeImage.BeginAnimation(OpacityProperty, null);
            ResizeFreezeImage.RenderTransform = null;
            ResizeFreezeImage.RenderTransformOrigin = new Point(0.5, 0.5);
            ResizeFreezeImage.Opacity = 1;
            ResizeFreezeImage.Width = _resizeFreezeDipWidth;
            ResizeFreezeImage.Height = _resizeFreezeDipHeight;
            ResizeFreezeImage.Source = _resizePreparedSnapshot;
            ResizeFreezeImage.Visibility = Visibility.Visible;

            ResizeFreezeBorder.BeginAnimation(OpacityProperty, null);
            ResizeFreezeBorder.Opacity = 1;
            ResizeFreezeBorder.Visibility = Visibility.Visible;
        }

        private void EndResizeFreezeIfNeeded()
        {
            if (!_isResizeFreezeActive)
            {
                _resizePreparedSnapshot = null;
                _isResizeFreezePending = false;
                return;
            }

            MainLayout.Visibility = _mainLayoutVisibilityBeforeResize;
            AnimateAndCleanupResizeFreezeOverlay();
        }

        private void CaptureResizeFreezeSnapshot()
        {
            if (RootGrid == null)
            {
                return;
            }

            _resizeFreezeDipWidth = RootGrid.ActualWidth;
            _resizeFreezeDipHeight = RootGrid.ActualHeight;
            if (_resizeFreezeDipWidth <= 0 || _resizeFreezeDipHeight <= 0)
            {
                return;
            }

            var dpi = VisualTreeHelper.GetDpi(RootGrid);
            int pixelWidth = Math.Max(1, (int)Math.Round(_resizeFreezeDipWidth * dpi.DpiScaleX));
            int pixelHeight = Math.Max(1, (int)Math.Round(_resizeFreezeDipHeight * dpi.DpiScaleY));

            var rtb = new RenderTargetBitmap(
                pixelWidth,
                pixelHeight,
                dpi.PixelsPerInchX,
                dpi.PixelsPerInchY,
                PixelFormats.Pbgra32);

            rtb.Render(RootGrid);
            rtb.Freeze();
            _resizePreparedSnapshot = rtb;
        }

        private void AnimateAndCleanupResizeFreezeOverlay()
        {
            StopResizeFreezeStoryboard();

            double newWidth = RootGrid.ActualWidth;
            double newHeight = RootGrid.ActualHeight;

            double scaleX = (_resizeFreezeDipWidth > 0) ? (newWidth / _resizeFreezeDipWidth) : 1;
            double scaleY = (_resizeFreezeDipHeight > 0) ? (newHeight / _resizeFreezeDipHeight) : 1;

            if (!double.IsFinite(scaleX) || scaleX <= 0) scaleX = 1;
            if (!double.IsFinite(scaleY) || scaleY <= 0) scaleY = 1;

            var scaleTransform = new ScaleTransform(1, 1);
            ResizeFreezeImage.RenderTransformOrigin = GetResizeTransformOrigin(_resizeSizingEdge);
            ResizeFreezeImage.RenderTransform = scaleTransform;

            var duration = TimeSpan.FromMilliseconds(160);
            var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };

            var storyboard = new Storyboard { FillBehavior = FillBehavior.Stop };

            storyboard.Children.Add(CreateDoubleAnimation(ResizeFreezeImage, UIElement.OpacityProperty, 1, 0, duration, ease));
            storyboard.Children.Add(CreateDoubleAnimation(ResizeFreezeBorder, UIElement.OpacityProperty, 1, 0, duration, ease));
            storyboard.Children.Add(CreateDoubleAnimation(scaleTransform, ScaleTransform.ScaleXProperty, 1, scaleX, duration, ease));
            storyboard.Children.Add(CreateDoubleAnimation(scaleTransform, ScaleTransform.ScaleYProperty, 1, scaleY, duration, ease));

            storyboard.Completed += (_, _) => CleanupResizeFreezeOverlay();

            _resizeFreezeStoryboard = storyboard;
            storyboard.Begin();
        }

        private static Timeline CreateDoubleAnimation(
            DependencyObject target,
            DependencyProperty property,
            double from,
            double to,
            TimeSpan duration,
            IEasingFunction? easing)
        {
            var anim = new DoubleAnimation
            {
                From = from,
                To = to,
                Duration = new Duration(duration),
                EasingFunction = easing
            };

            Storyboard.SetTarget(anim, target);
            Storyboard.SetTargetProperty(anim, new PropertyPath(property));
            return anim;
        }

        private static Point GetResizeTransformOrigin(int sizingEdge)
        {
            return sizingEdge switch
            {
                WMSZ_LEFT => new Point(1, 0.5),
                WMSZ_RIGHT => new Point(0, 0.5),
                WMSZ_TOP => new Point(0.5, 1),
                WMSZ_BOTTOM => new Point(0.5, 0),
                WMSZ_TOPLEFT => new Point(1, 1),
                WMSZ_TOPRIGHT => new Point(0, 1),
                WMSZ_BOTTOMLEFT => new Point(1, 0),
                WMSZ_BOTTOMRIGHT => new Point(0, 0),
                _ => new Point(0.5, 0.5)
            };
        }

        private void CleanupResizeFreezeOverlay()
        {
            StopResizeFreezeStoryboard();

            ResizeFreezeImage.BeginAnimation(OpacityProperty, null);
            ResizeFreezeImage.RenderTransform = null;
            ResizeFreezeImage.Source = null;
            ResizeFreezeImage.Visibility = Visibility.Collapsed;
            ResizeFreezeImage.Opacity = 1;
            ResizeFreezeImage.Width = double.NaN;
            ResizeFreezeImage.Height = double.NaN;

            ResizeFreezeBorder.BeginAnimation(OpacityProperty, null);
            ResizeFreezeBorder.Visibility = Visibility.Collapsed;
            ResizeFreezeBorder.Opacity = 1;

            _resizePreparedSnapshot = null;
            _resizeFreezeDipWidth = 0;
            _resizeFreezeDipHeight = 0;
            _resizeSizingEdge = 0;
            _isResizeFreezeActive = false;
        }

        private void StopResizeFreezeStoryboard()
        {
            if (_resizeFreezeStoryboard == null)
            {
                return;
            }

            try
            {
                _resizeFreezeStoryboard.Stop();
            }
            catch
            {
            }
            finally
            {
                _resizeFreezeStoryboard = null;
            }
        }

        private void RestoreWindowPlacement()
        {
            if (!ViewModel.Settings.RememberWindowPosition)
                return;

            if (ViewModel.Settings.WindowWidth > 0)
                Width = ViewModel.Settings.WindowWidth;
            if (ViewModel.Settings.WindowHeight > 0)
                Height = ViewModel.Settings.WindowHeight;
            if (ViewModel.Settings.WindowLeft >= 0)
                Left = ViewModel.Settings.WindowLeft;

            if (ViewModel.Settings.WindowTop >= 0)
                Top = ViewModel.Settings.WindowTop;
            if (ViewModel.Settings.IsMaximized)
                WindowState = WindowState.Maximized;
        }

        private void FadeInWindow()
        {
            const double durationMs = 120;
            BeginAnimation(OpacityProperty, null);
            var animation = new DoubleAnimation
            {
                From = 0,
                To = 1,
                Duration = TimeSpan.FromMilliseconds(durationMs),
                EasingFunction = new QuadraticEase()
            };
            BeginAnimation(OpacityProperty, animation);
        }

        private static bool IsTypingTextInput()
        {
            var focused = Keyboard.FocusedElement as DependencyObject;
            while (focused != null)
            {
                if (focused is System.Windows.Controls.Primitives.TextBoxBase ||
                    focused is PasswordBox ||
                    focused is System.Windows.Controls.RichTextBox)
                {
                    return true;
                }

                if (focused is System.Windows.Controls.ComboBox comboBox && comboBox.IsEditable)
                {
                    return true;
                }

                focused = VisualTreeHelper.GetParent(focused);
            }

            return false;
        }

        private static Key GetEffectiveKey(System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.System && e.SystemKey != Key.None)
            {
                return e.SystemKey;
            }

            if (e.Key == Key.ImeProcessed && e.ImeProcessedKey != Key.None)
            {
                return e.ImeProcessedKey;
            }

            if (e.Key == Key.DeadCharProcessed && e.DeadCharProcessedKey != Key.None)
            {
                return e.DeadCharProcessedKey;
            }

            return e.Key;
        }

        private static CultureInfo? GetPreferredEnglishInputLanguage()
        {
            try
            {
                var languages = InputLanguageManager.Current.AvailableInputLanguages;
                CultureInfo? fallback = null;
                foreach (var item in languages)
                {
                    if (item is not CultureInfo culture)
                    {
                        continue;
                    }

                    if (!string.Equals(culture.TwoLetterISOLanguageName, "en", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (string.Equals(culture.Name, "en-US", StringComparison.OrdinalIgnoreCase))
                    {
                        return culture;
                    }

                    fallback ??= culture;
                }

                return fallback;
            }
            catch
            {
                return null;
            }
        }

        [DllImport("imm32.dll")]
        private static extern IntPtr ImmGetContext(IntPtr hWnd);

        [DllImport("imm32.dll")]
        private static extern bool ImmSetOpenStatus(IntPtr hIMC, bool fOpen);

        [DllImport("imm32.dll")]
        private static extern bool ImmReleaseContext(IntPtr hWnd, IntPtr hIMC);

        [DllImport("imm32.dll")]
        private static extern bool ImmSetConversionStatus(IntPtr hIMC, int fdwConversion, int fdwSentence);

        [DllImport("imm32.dll")]
        private static extern bool ImmGetConversionStatus(IntPtr hIMC, out int fdwConversion, out int fdwSentence);

        private const int IME_CMODE_ALPHANUMERIC = 0x0000;

        private void ApplyEnglishInputModeForWindow()
        {
            if (_isApplyingEnglishInputMode || ViewModel.IsRenamingFileName || IsTypingTextInput())
            {
                return;
            }

            _isApplyingEnglishInputMode = true;
            try
            {
                var english = GetPreferredEnglishInputLanguage();
                if (english != null)
                {
                    InputLanguageManager.Current.CurrentInputLanguage = english;
                }

                InputMethod.SetPreferredImeState(this, InputMethodState.Off);
                if (Keyboard.FocusedElement is DependencyObject focusedElement)
                {
                    InputMethod.SetPreferredImeState(focusedElement, InputMethodState.Off);
                }

                ForceDisableImeViaWin32();
            }
            catch
            {
            }
            finally
            {
                _isApplyingEnglishInputMode = false;
            }
        }

        private void ForceDisableImeViaWin32()
        {
            try
            {
                if (PresentationSource.FromVisual(this) is not HwndSource hwndSource)
                    return;

                var hwnd = hwndSource.Handle;
                if (hwnd == IntPtr.Zero)
                    return;

                var hIMC = ImmGetContext(hwnd);
                if (hIMC == IntPtr.Zero)
                    return;

                try
                {
                    ImmSetOpenStatus(hIMC, false);

                    ImmGetConversionStatus(hIMC, out int currentConversion, out int currentSentence);
                    if (currentConversion != IME_CMODE_ALPHANUMERIC)
                    {
                        ImmSetConversionStatus(hIMC, IME_CMODE_ALPHANUMERIC, currentSentence);
                    }
                }
                finally
                {
                    ImmReleaseContext(hwnd, hIMC);
                }
            }
            catch
            {
            }
        }
        internal void ApplyStartupEnglishInputMode()
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(ApplyEnglishInputModeForWindow));
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(ApplyEnglishInputModeForWindow));
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(async () =>
            {
                await Task.Delay(300);
                ApplyEnglishInputModeForWindow();
            }));
        }

        private bool TryHandleWindowShortcut(System.Windows.Input.KeyEventArgs e)
        {
            if (_isFolderSwitchOpen || ViewModel.IsRenamingFileName)
            {
                return false;
            }

            var modifiers = Keyboard.Modifiers;
            var key = GetEffectiveKey(e);
            var typingText = IsTypingTextInput();

            if (modifiers == ModifierKeys.Control)
            {
                if (!typingText && ViewModel.IsMangaMode && !ViewModel.ShowWaterfallView)
                {
                    switch (key)
                    {
                        case Key.Space:
                        case Key.S:
                            ViewModel.ToggleMangaAutoScrollCommand?.Execute(null);
                            return true;
                        case Key.Left:
                        case Key.Up:
                        case Key.PageUp:
                            GoMangaPage(-1);
                            return true;
                        case Key.Right:
                        case Key.Down:
                        case Key.PageDown:
                            GoMangaPage(1);
                            return true;
                    }
                }

                switch (key)
                {
                    case Key.O:
                        ViewModel.OpenFileCommand?.Execute(null);
                        return true;
                    case Key.F:
                        ViewModel.OpenFolderCommand?.Execute(null);
                        return true;
                    case Key.OemComma:
                        OpenSettingsWindow(openFavorites: false);
                        return true;
                    case Key.D0:
                    case Key.NumPad0:
                        if (!typingText)
                        {
                            ViewModel.ToggleFitToActualCommand?.Execute(null);
                            return true;
                        }
                        break;
                    case Key.C:
                        if (!typingText)
                        {
                            ViewModel.CopyToClipboardCommand?.Execute(null);
                            return true;
                        }
                        break;
                    case Key.P:
                        OpenPrintWindow();
                        return true;
                }
            }

            if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
            {
                switch (key)
                {
                    case Key.F:
                        ViewModel.ToggleFilterCommand?.Execute(null);
                        return true;
                    case Key.B:
                        OpenFavoritesPage();
                        return true;
                }
            }

            if (typingText)
            {
                return false;
            }

            if (ViewModel.ShowWaterfallView && WaterfallViewControl != null &&
                WaterfallViewControl.HandleKey(key, modifiers))
            {
                return true;
            }

            if (TryHandleMangaPageKey(key, modifiers))
            {
                return true;
            }

            if (modifiers == ModifierKeys.None)
            {
                switch (key)
                {
                    case Key.Left:
                    case Key.A:
                    case Key.PageUp:
                        PauseMangaAutoScrollForUserInteraction();
                        ViewModel.GoPreviousCommand?.Execute(null);
                        return true;
                    case Key.Right:
                    case Key.D:
                    case Key.Space:
                    case Key.PageDown:
                        PauseMangaAutoScrollForUserInteraction();
                        ViewModel.GoNextCommand?.Execute(null);
                        return true;
                    case Key.Up:
                        if (TryScrollMangaWithArrow(-1))
                        {
                            return true;
                        }

                        ViewModel.GoPreviousCommand?.Execute(null);
                        return true;
                    case Key.Down:
                        if (TryScrollMangaWithArrow(1))
                        {
                            return true;
                        }

                        ViewModel.GoNextCommand?.Execute(null);
                        return true;
                    case Key.Home:
                        PauseMangaAutoScrollForUserInteraction();
                        ViewModel.GoToFirstCommand?.Execute(null);
                        return true;
                    case Key.End:
                        PauseMangaAutoScrollForUserInteraction();
                        ViewModel.GoToLastCommand?.Execute(null);
                        return true;
                    case Key.F11:
                        ViewModel.ToggleFullScreenCommand?.Execute(null);
                        return true;
                    case Key.I:
                        ViewModel.ToggleInfoPanelCommand?.Execute(null);
                        return true;
                    case Key.F2:
                        ViewModel.OpenInfoPanelAndRenameFileNameCommand?.Execute(null);
                        return true;
                    case Key.M:
                        ViewModel.ToggleViewModeCommand?.Execute(null);
                        return true;
                    case Key.B:
                        ViewModel.ToggleBookmarkCommand?.Execute(null);
                        return true;
                    case Key.S:
                        ViewModel.ToggleSlideShowCommand?.Execute(null);
                        return true;
                    case Key.E:
                        ViewModel.ToggleSharpenCommand?.Execute(null);
                        return true;
                    case Key.Add:
                    case Key.OemPlus:
                        PauseMangaAutoScrollForUserInteraction();
                        ViewModel.ZoomInCommand?.Execute(null);
                        return true;
                    case Key.Subtract:
                    case Key.OemMinus:
                        PauseMangaAutoScrollForUserInteraction();
                        ViewModel.ZoomOutCommand?.Execute(null);
                        return true;
                    case Key.Delete:
                        ViewModel.DeleteImageCommand?.Execute(null);
                        return true;
                }
            }

            if (modifiers == ModifierKeys.Shift && key == Key.OemPlus)
            {
                ViewModel.ZoomInCommand?.Execute(null);
                return true;
            }

            return false;
        }

        private bool TryScrollMangaWithArrow(int direction)
        {
            if (!ViewModel.IsMangaMode || ViewModel.ShowWaterfallView || direction == 0)
            {
                return false;
            }

            var mangaScrollViewer = TryGetMangaScrollViewer();
            if (mangaScrollViewer == null || !mangaScrollViewer.IsLoaded || !mangaScrollViewer.IsVisible)
            {
                return true;
            }

            const double minStep = 40;
            var maxStep = Math.Max(
                800,
                Math.Max(SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight));

            direction = Math.Sign(direction);
            var step = Math.Clamp(ViewModel.Settings.MangaKeyboardScrollStep, minStep, maxStep);
            PauseMangaAutoScrollForUserInteraction();
            ScrollMangaBy(direction * step);
            return true;
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                MaximizeButton_Click(sender, e);
            }
            else
            {
                if (WindowState == WindowState.Maximized)
                {
                    _dragStartMousePosition = e.GetPosition(this);
                    _isDraggingMaximizedWindow = true;

                    TitleBar.CaptureMouse();
                }
                else
                {
                    _isNormalWindowDragging = true;
                    DragMove();
                }
            }
        }

        private void TitleBar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_isDraggingMaximizedWindow)
            {
                _isDraggingMaximizedWindow = false;
                TitleBar.ReleaseMouseCapture();
            }
            _isNormalWindowDragging = false;
        }

        private void TitleBar_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (_isDraggingMaximizedWindow && e.LeftButton == MouseButtonState.Pressed)
            {
                Point currentMousePosition = e.GetPosition(this);

                double deltaX = currentMousePosition.X - _dragStartMousePosition.X;
                double deltaY = currentMousePosition.Y - _dragStartMousePosition.Y;

                if (Math.Abs(deltaX) > 5 || Math.Abs(deltaY) > 5)
                {
                    RestoreAndDragMaximizedWindow(currentMousePosition);
                }
            }
        }
        private void UpdateMaximizeGlyph()
        {
            var maximized = WindowState == WindowState.Maximized;
            MaximizeIcon_Normal.Visibility = maximized ? Visibility.Collapsed : Visibility.Visible;
            MaximizeIcon_Restore.Visibility = maximized ? Visibility.Visible : Visibility.Collapsed;
            MaximizeButton.SetResourceReference(ToolTipProperty, maximized ? "WindowButton_Restore" : "WindowButton_Maximize");
        }

        private const double CompactToolbarWidth = 1000;

        public static readonly DependencyProperty IsCompactToolbarProperty =
            DependencyProperty.Register(nameof(IsCompactToolbar), typeof(bool), typeof(MainWindow), new PropertyMetadata(false));

        public bool IsCompactToolbar
        {
            get => (bool)GetValue(IsCompactToolbarProperty);
            set => SetValue(IsCompactToolbarProperty, value);
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            var compact = sizeInfo.NewSize.Width < CompactToolbarWidth;
            if (compact != IsCompactToolbar)
            {
                IsCompactToolbar = compact;
            }
        }

        private void ToolbarMoreButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement button && button.ContextMenu is { } menu)
            {
                menu.PlacementTarget = button;
                menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
                menu.IsOpen = true;
            }
        }

        private void MainContextMenu_ButtonClick(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.ContextMenu menu
                && e.OriginalSource is DependencyObject source
                && !Controls.MenuAssist.GetKeepsMenuOpen(source))
            {
                menu.IsOpen = false;
            }
        }

        private void UpdateWindowTitle()
        {
            var appTitle = TryFindResource("App_Title") as string ?? "漫遊";
            var fileName = ViewModel.CurrentImage?.FileName;
            Title = string.IsNullOrEmpty(fileName) ? appTitle : $"{fileName} - {appTitle}";
        }

        private void MinimizeButton_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }
        private void MaximizeButton_Click(object sender, RoutedEventArgs e)
        {
            if (WindowState == WindowState.Maximized)
            {
                WindowState = WindowState.Normal;

                UpdateMaximizeGlyph();
            }
            else
            {
                WindowState = WindowState.Maximized;

                UpdateMaximizeGlyph();
            }
        }

        private void RestoreAndDragMaximizedWindow(Point currentMousePos)
        {
            _isDraggingMaximizedWindow = false;
            TitleBar.ReleaseMouseCapture();

            var screenPoint = PointToScreen(currentMousePos);

            var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)screenPoint.X, (int)screenPoint.Y));
            double targetWidth = screen.WorkingArea.Width * 0.5;
            double targetHeight = screen.WorkingArea.Height * 0.75;

            double relativeX = currentMousePos.X / ActualWidth;

            WindowState = WindowState.Normal;

            UpdateMaximizeGlyph();

            UpdateLayout();

            Width = targetWidth;
            Height = targetHeight;

            double newLeft = screenPoint.X - (targetWidth * relativeX);
            double newTop = screenPoint.Y - currentMousePos.Y;

            newLeft = Math.Max(screen.WorkingArea.Left, Math.Min(newLeft, screen.WorkingArea.Right - targetWidth));
            newTop = Math.Max(screen.WorkingArea.Top, Math.Min(newTop, screen.WorkingArea.Bottom - targetHeight));

            Left = newLeft;
            Top = newTop;

            try
            {
                DragMove();
            }
            catch
            {
            }
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private bool _hasLoggedFirstActivation;

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            StartupTrace.Log("Window_Loaded（第一次排版完成）");
            ScheduleFitToWindowUpdate();
        }

        private void OpenSettingsMenuItem_Click(object sender, RoutedEventArgs e)
        {
            OpenSettingsWindow(openFavorites: false);
        }

        private void OpenFavoritesPage()
        {
            OpenSettingsWindow(openFavorites: true);
        }

        private void OpenSettingsWindow(bool openFavorites)
        {
            var settingsWindow = new MenuInterface(ViewModel.Settings)
            {
                Owner = this
            };
            settingsWindow.SetSharpenPreviewSource(ViewModel.DisplayImage);
            if (openFavorites)
            {
                settingsWindow.OpenFavoritesPage();
            }
            settingsWindow.ShowDialog();
            ThemeManager.Apply(ViewModel.Settings.Theme);
        }

        private void PrintButton_Click(object sender, RoutedEventArgs e)
        {
            OpenPrintWindow();
        }

        private void PrintMenuItem_Click(object sender, RoutedEventArgs e)
        {
            OpenPrintWindow();
        }

        private async void OpenPrintWindow()
        {
            var printImage = await ViewModel.GetFullResolutionDisplayImageAsync();
            if (printImage == null)
            {
                System.Windows.MessageBox.Show("沒有可列印的圖片", "提示",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                var printWindow = new PrintWindow(printImage, ViewModel.CurrentImage?.FilePath)
                {
                    Owner = this
                };
                printWindow.ShowDialog();
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"開啟列印視窗失敗: {ex.Message}", "錯誤",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ViewModel_BatchPrintRequested(object? sender, IReadOnlyList<ImageInfo> images)
        {
            if (images == null || images.Count == 0)
            {
                ViewModel.StatusMessage = "沒有可列印的圖片";
                return;
            }

            var printable = images
                .Where(img => img.SourceKind == ImageSourceKind.File &&
                              !string.IsNullOrWhiteSpace(img.FilePath) &&
                              File.Exists(img.FilePath))
                .ToList();

            if (printable.Count == 0)
            {
                ViewModel.StatusMessage = "沒有可列印的圖片";
                return;
            }

            var skipped = images.Count - printable.Count;
            BatchPrintDialog dialog;
            try
            {
                dialog = new BatchPrintDialog(printable)
                {
                    Owner = this
                };
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"開啟批次列印失敗: {ex.Message}", "錯誤",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                ViewModel.StatusMessage = $"開啟批次列印失敗: {ex.Message}";
                return;
            }

            try
            {
                if (dialog.ShowDialog() != true)
                {
                    return;
                }
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"開啟批次列印失敗: {ex.Message}", "錯誤",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                ViewModel.StatusMessage = $"開啟批次列印失敗: {ex.Message}";
                return;
            }

            var selected = dialog.GetSelectedImages();
            if (selected.Count == 0)
            {
                ViewModel.StatusMessage = "沒有可列印的圖片";
                return;
            }

            var printDialog = new System.Windows.Controls.PrintDialog();
            if (printDialog.ShowDialog() != true)
            {
                return;
            }

            var copies = Math.Max(1, Math.Min(99, dialog.Copies));
            printDialog.PrintTicket.CopyCount = copies;

            int printed = 0;
            int failed = 0;
            foreach (var image in selected)
            {
                var bitmap = _batchPrintImageService.LoadImage(image.FilePath);
                if (bitmap == null)
                {
                    failed++;
                    continue;
                }

                try
                {
                    printDialog.PrintTicket.CopyCount = copies;
                    var visual = CreateBatchPrintVisual(bitmap, printDialog);
                    var documentName = Path.GetFileName(image.FilePath);
                    printDialog.PrintVisual(visual, documentName);
                    printed++;
                }
                catch
                {
                    failed++;
                }
            }

            var totalSkipped = skipped + failed;
            if (printed == 0)
            {
                ViewModel.StatusMessage = "沒有可列印的圖片";
            }
            else if (totalSkipped > 0)
            {
                ViewModel.StatusMessage = $"已傳送列印任務: {printed} 張，跳過 {totalSkipped} 張";
            }
            else
            {
                ViewModel.StatusMessage = $"已傳送列印任務: {printed} 張";
            }
        }

        private static DrawingVisual CreateBatchPrintVisual(BitmapSource image, System.Windows.Controls.PrintDialog printDialog)
        {
            var visual = new DrawingVisual();

            using (var dc = visual.RenderOpen())
            {
                var printableWidth = printDialog.PrintableAreaWidth;
                var printableHeight = printDialog.PrintableAreaHeight;

                if (printableWidth <= 0 || printableHeight <= 0)
                {
                    printableWidth = image.PixelWidth;
                    printableHeight = image.PixelHeight;
                }

                var scale = Math.Min(printableWidth / image.PixelWidth, printableHeight / image.PixelHeight);
                var finalWidth = image.PixelWidth * scale;
                var finalHeight = image.PixelHeight * scale;
                var x = (printableWidth - finalWidth) / 2;
                var y = (printableHeight - finalHeight) / 2;

                dc.DrawImage(image, new Rect(x, y, finalWidth, finalHeight));
            }

            return visual;
        }

        private void ViewModel_BatchRenameRequested(object? sender, IReadOnlyList<ImageInfo> images)
        {
            if (images == null || images.Count == 0)
            {
                ViewModel.StatusMessage = "沒有可重新命名的圖片";
                return;
            }

            var dialog = new BatchRenameDialog(images)
            {
                Owner = this
            };

            if (dialog.ShowDialog() == true)
            {
                ViewModel.ApplyBatchRename(images, dialog.Prefix, dialog.StartNumber, dialog.NumberPadding);
            }
        }

        private void ViewModel_BatchZipRequested(object? sender, MainViewModel.BatchZipRequest request)
        {
            if (request == null || request.Images.Count == 0)
            {
                ViewModel.StatusMessage = "沒有可壓縮的圖片";
                return;
            }

            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = LanguageManager.GetString("BatchZip_SaveTitle"),
                Filter = LanguageManager.GetString("BatchZip_SaveFilter"),
                DefaultExt = ".zip",
                AddExtension = true,
                OverwritePrompt = true,
                FileName = GetDefaultBatchZipName(request.Images)
            };

            var initialDirectory = GetBatchZipInitialDirectory(request.Images);
            if (!string.IsNullOrWhiteSpace(initialDirectory))
            {
                dialog.InitialDirectory = initialDirectory;
            }

            if (dialog.ShowDialog() == true)
            {
                ViewModel.ApplyBatchZip(request.Images, dialog.FileName, request.SkippedCount);
            }
        }

        private string GetBatchZipInitialDirectory(IReadOnlyList<ImageInfo> images)
        {
            if (!string.IsNullOrWhiteSpace(ViewModel.CurrentFolderPath) &&
                Directory.Exists(ViewModel.CurrentFolderPath))
            {
                return ViewModel.CurrentFolderPath;
            }

            var first = images.FirstOrDefault();
            if (first != null && !string.IsNullOrWhiteSpace(first.FilePath))
            {
                return Path.GetDirectoryName(first.FilePath) ?? string.Empty;
            }

            return string.Empty;
        }

        private string GetDefaultBatchZipName(IReadOnlyList<ImageInfo> images)
        {
            if (!string.IsNullOrWhiteSpace(ViewModel.CurrentFolderPath) &&
                Directory.Exists(ViewModel.CurrentFolderPath))
            {
                var folderName = Path.GetFileName(
                    ViewModel.CurrentFolderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (!string.IsNullOrWhiteSpace(folderName))
                {
                    return $"{folderName}.zip";
                }
            }

            if (images.Count == 1 && !string.IsNullOrWhiteSpace(images[0].FilePath))
            {
                var baseName = Path.GetFileNameWithoutExtension(images[0].FilePath);
                if (!string.IsNullOrWhiteSpace(baseName))
                {
                    return $"{baseName}.zip";
                }
            }

            return "images.zip";
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            ViewModel.BatchPrintRequested -= ViewModel_BatchPrintRequested;
            ViewModel.BatchRenameRequested -= ViewModel_BatchRenameRequested;
            ViewModel.BatchZipRequested -= ViewModel_BatchZipRequested;

            if (_isResizeFreezeActive)
            {
                MainLayout.Visibility = _mainLayoutVisibilityBeforeResize;
                CleanupResizeFreezeOverlay();
            }

            if (ViewModel.IsFullScreen)
            {
                ExitFullScreen();
            }

            _fullScreenBarHideTimer?.Stop();
            _mangaAutoScrollTimer?.Stop();
            _thumbnailPriorityTimer.Stop();
            StopMangaMiddleAutoScroll();

            _folderSwitchThumbnailCts?.Cancel();
            _folderSwitchThumbnailCts?.Dispose();
            _folderSwitchImageService.Dispose();
            _batchPrintImageService.Dispose();

            if (ViewModel.Settings.RememberWindowPosition)
            {
                ViewModel.Settings.WindowWidth = Width;
                ViewModel.Settings.WindowHeight = Height;
                ViewModel.Settings.WindowLeft = Left;
                ViewModel.Settings.WindowTop = Top;
                ViewModel.Settings.IsMaximized = WindowState == WindowState.Maximized;
            }

            ViewModel.Dispose();
        }

        private void Window_StateChanged(object sender, EventArgs e)
        {
            if (StartupTrace.IsActive)
            {
                StartupTrace.Log($"WindowState = {WindowState}");
            }

            UpdateMaximizeGlyph();

        }

        private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (ViewModel.IsRenamingFileName)
            {
                if (e.Key == Key.Escape)
                {
                    ViewModel.CancelRenameFileNameCommand.Execute(null);
                    e.Handled = true;
                }
                return;
            }

            if (e.Key == Key.Escape)
            {
                if (ViewModel.IsFullScreen)
                {
                    ViewModel.IsFullScreen = false;
                    e.Handled = true;
                }
                else if (ViewModel.IsSlideShowActive)
                {
                    ViewModel.ToggleSlideShowCommand.Execute(null);
                    e.Handled = true;
                }
                else if (ViewModel.ShowWaterfallView)
                {
                    ViewModel.ShowWaterfallView = false;
                    e.Handled = true;
                }
                else if (ViewModel.ReturnToWaterfallOnEscape)
                {
                    ViewModel.ShowWaterfallView = true;
                    e.Handled = true;
                }
                else
                {
                    Close();
                }
            }
        }

        private void InfoPanelFileNameTextBlock_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (ViewModel.BeginRenameFileNameCommand.CanExecute(null))
            {
                ViewModel.BeginRenameFileNameCommand.Execute(null);
                e.Handled = true;
            }
        }

        private void InfoPanelFileNameTextBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (sender is not System.Windows.Controls.TextBox textBox || !textBox.IsVisible)
            {
                return;
            }

            textBox.Dispatcher.BeginInvoke(new Action(() =>
            {
                textBox.Focus();
                textBox.SelectAll();
            }), DispatcherPriority.Input);
        }

        private void InfoPanelFileNameTextBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                ViewModel.ConfirmRenameFileNameCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                ViewModel.CancelRenameFileNameCommand.Execute(null);
                e.Handled = true;
            }
        }

        private void InfoPanelFileNameTextBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (ViewModel.IsRenamingFileName)
            {
                ViewModel.CancelRenameFileNameCommand.Execute(null);
            }
        }

        private sealed partial class FolderSwitchEntry : ObservableObject
        {
            public FolderSwitchEntry(string fullPath, string displayName, bool exists, bool isParent, string? coverPath)
            {
                FullPath = fullPath;
                DisplayName = displayName;
                Exists = exists;
                IsParent = isParent;
                CoverPath = coverPath;
            }

            public string FullPath { get; }
            public string DisplayName { get; }
            public bool Exists { get; }
            public bool IsParent { get; }
            public string? CoverPath { get; }

            [ObservableProperty]
            private BitmapSource? _coverThumbnail;

            [ObservableProperty]
            private bool _isCoverLoading;
        }

        private int GetFolderSwitchCoverSize()
        {
            var size = ViewModel.Settings?.ThumbnailSize ?? 48;
            return Math.Clamp(size, 40, 64);
        }

        private void FolderSwitchOverlay_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (!_isFolderSwitchOpen)
                return;

            CloseFolderSwitchOverlay();
        }

        private void FolderSwitchOverlayContent_MouseDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
        }

        private async void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            StopMangaMiddleAutoScroll();

            if (ViewModel.IsRenamingFileName)
            {
                return;
            }

            var key = GetEffectiveKey(e);

            if (!_isFolderSwitchOpen)
            {
                if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && key == Key.Tab)
                {
                    ShowFolderSwitchOverlay();
                    e.Handled = true;
                    return;
                }

                if (TryHandleWindowShortcut(e))
                {
                    e.Handled = true;
                }
                return;
            }

            switch (key)
            {
                case Key.Escape:
                    CloseFolderSwitchOverlay();
                    e.Handled = true;
                    break;
                case Key.Enter:
                    e.Handled = true;
                    await CommitFolderSwitchSelectionAsync();
                    break;
                case Key.Left:
                    MoveFolderSwitchSelection(-1);
                    e.Handled = true;
                    break;
                case Key.Right:
                    MoveFolderSwitchSelection(1);
                    e.Handled = true;
                    break;
                case Key.Up:
                    MoveFolderSwitchSelection(-1);
                    e.Handled = true;
                    break;
                case Key.Q:
                    e.Handled = true;
                    CloseFolderSwitchOverlay();
                    break;
                case Key.Down:
                    MoveFolderSwitchSelection(1);
                    e.Handled = true;
                    break;
                case Key.Tab:
                    MoveFolderSwitchSelection(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
                    e.Handled = true;
                    break;
            }
        }

        private async void Window_PreviewKeyUp(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (!_isFolderSwitchOpen)
                return;

            if (e.Key != Key.LeftCtrl && e.Key != Key.RightCtrl)
                return;

            if (Keyboard.IsKeyDown(Key.LeftCtrl) || Keyboard.IsKeyDown(Key.RightCtrl))
                return;

            e.Handled = true;
            await CommitFolderSwitchSelectionAsync();
        }

        private void ShowFolderSwitchOverlay()
        {
            if (_isFolderSwitchOpen)
                return;

            var entries = BuildFavoriteFolderSwitchEntries();
            if (entries.Count == 0)
            {
                ViewModel.StatusMessage = "暫無收藏資料夾";
                return;
            }

            _folderSwitchEntries = entries;
            _folderSwitchBaseDirectory = string.Empty;
            _folderSwitchSelectedIndex = GetFavoriteFolderSelectionIndex(entries);
            _folderSwitchWindowStart = 0;

            FolderSwitchBasePathText.Text = $"共 {entries.Count} 個收藏資料夾";

            _isFolderSwitchOpen = true;
            FolderSwitchOverlay.Visibility = Visibility.Visible;

            _folderSwitchThumbnailCts?.Cancel();
            _folderSwitchThumbnailCts?.Dispose();
            _folderSwitchThumbnailCts = new CancellationTokenSource();

            RefreshFolderSwitchVisibleItems();
            FolderSwitchListBox.Focus();
        }

        private void CloseFolderSwitchOverlay()
        {
            if (!_isFolderSwitchOpen)
                return;

            _isFolderSwitchOpen = false;
            _isFolderSwitchCommitInProgress = false;

            FolderSwitchOverlay.Visibility = Visibility.Collapsed;
            FolderSwitchBasePathText.Text = string.Empty;

            FolderSwitchMoreLeft.Visibility = Visibility.Collapsed;
            FolderSwitchMoreRight.Visibility = Visibility.Collapsed;

            _folderSwitchVisibleEntries.Clear();
            _folderSwitchEntries = new List<FolderSwitchEntry>();
            _folderSwitchBaseDirectory = string.Empty;
            _folderSwitchSelectedIndex = 0;
            _folderSwitchWindowStart = 0;

            _folderSwitchThumbnailCts?.Cancel();
            _folderSwitchThumbnailCts?.Dispose();
            _folderSwitchThumbnailCts = null;
        }

        private static int GetFolderSwitchDefaultSelectionIndex(List<FolderSwitchEntry> entries)
        {
            if (entries.Count <= 0)
                return 0;

            if (entries[0].IsParent && entries.Count > 1)
                return 1;

            return 0;
        }

        private async Task CommitFolderSwitchSelectionAsync()
        {
            if (!_isFolderSwitchOpen || _isFolderSwitchCommitInProgress)
                return;

            _isFolderSwitchCommitInProgress = true;

            try
            {
                var entry = GetFolderSwitchSelectedEntry();
                CloseFolderSwitchOverlay();

                if (entry == null)
                    return;

                if (!entry.Exists || (!Directory.Exists(entry.FullPath) && !File.Exists(entry.FullPath)))
                {
                    ViewModel.StatusMessage = "收藏路徑不存在";
                    return;
                }

                if (Directory.Exists(entry.FullPath))
                {
                    await ViewModel.LoadFolder(entry.FullPath);
                }
                else
                {
                    await ViewModel.LoadImageFromPath(entry.FullPath);
                }
            }
            catch (Exception ex)
            {
                ViewModel.StatusMessage = $"切換目錄失敗: {ex.Message}";
            }
            finally
            {
                _isFolderSwitchCommitInProgress = false;
            }
        }

        private FolderSwitchEntry? GetFolderSwitchSelectedEntry()
        {
            if (_folderSwitchEntries.Count == 0)
                return null;

            if (_folderSwitchSelectedIndex < 0 || _folderSwitchSelectedIndex >= _folderSwitchEntries.Count)
                return null;

            return _folderSwitchEntries[_folderSwitchSelectedIndex];
        }

        private void MoveFolderSwitchSelection(int delta)
        {
            if (!_isFolderSwitchOpen || _folderSwitchEntries.Count == 0)
                return;

            var total = _folderSwitchEntries.Count;
            var nextIndex = _folderSwitchSelectedIndex + delta;

            if (nextIndex < 0)
                nextIndex = total - 1;
            else if (nextIndex >= total)
                nextIndex = 0;

            _folderSwitchSelectedIndex = nextIndex;

            EnsureFolderSwitchSelectionVisible();
            RefreshFolderSwitchVisibleItems();
        }

        private void SelectFolderSwitchParent()
        {
            if (!_isFolderSwitchOpen || _folderSwitchEntries.Count == 0)
                return;

            if (!_folderSwitchEntries[0].IsParent)
                return;

            _folderSwitchSelectedIndex = 0;
            EnsureFolderSwitchSelectionVisible();
            RefreshFolderSwitchVisibleItems();
        }

        private void SelectFolderSwitchFirstChild()
        {
            if (!_isFolderSwitchOpen || _folderSwitchEntries.Count == 0)
                return;

            var childIndex = _folderSwitchEntries[0].IsParent ? 1 : 0;
            if (childIndex >= _folderSwitchEntries.Count)
                return;

            _folderSwitchSelectedIndex = childIndex;
            EnsureFolderSwitchSelectionVisible();
            RefreshFolderSwitchVisibleItems();
        }

        private void BrowseFolderSwitchToParent()
        {
            if (!_isFolderSwitchOpen || string.IsNullOrWhiteSpace(_folderSwitchBaseDirectory))
                return;

            string? parentDirectory;
            try
            {
                parentDirectory = Directory.GetParent(_folderSwitchBaseDirectory)?.FullName;
            }
            catch
            {
                parentDirectory = null;
            }

            if (string.IsNullOrWhiteSpace(parentDirectory) || !Directory.Exists(parentDirectory))
                return;

            var previousBaseDirectory = _folderSwitchBaseDirectory;

            _folderSwitchBaseDirectory = parentDirectory;
            FolderSwitchBasePathText.Text = parentDirectory;

            _folderSwitchEntries = BuildFolderSwitchEntries(parentDirectory);

            var targetIndex = -1;
            for (var i = 0; i < _folderSwitchEntries.Count; i++)
            {
                if (string.Equals(_folderSwitchEntries[i].FullPath, previousBaseDirectory, StringComparison.OrdinalIgnoreCase))
                {
                    targetIndex = i;
                    break;
                }
            }

            _folderSwitchSelectedIndex = targetIndex >= 0
                ? targetIndex
                : GetFolderSwitchDefaultSelectionIndex(_folderSwitchEntries);

            _folderSwitchWindowStart = 0;
            RefreshFolderSwitchVisibleItems();
        }

        private void BrowseFolderSwitchIntoSelectedFolder()
        {
            if (!_isFolderSwitchOpen || _folderSwitchEntries.Count == 0)
                return;

            var entry = GetFolderSwitchSelectedEntry();
            if (entry == null)
                return;

            if (!Directory.Exists(entry.FullPath))
                return;

            var previousBaseDirectory = _folderSwitchBaseDirectory;
            var nextBaseDirectory = entry.FullPath;

            if (string.Equals(previousBaseDirectory, nextBaseDirectory, StringComparison.OrdinalIgnoreCase))
                return;

            _folderSwitchBaseDirectory = nextBaseDirectory;
            FolderSwitchBasePathText.Text = nextBaseDirectory;

            _folderSwitchEntries = BuildFolderSwitchEntries(nextBaseDirectory);

            if (entry.IsParent && !string.IsNullOrWhiteSpace(previousBaseDirectory))
            {
                var targetIndex = -1;
                for (var i = 0; i < _folderSwitchEntries.Count; i++)
                {
                    if (string.Equals(_folderSwitchEntries[i].FullPath, previousBaseDirectory, StringComparison.OrdinalIgnoreCase))
                    {
                        targetIndex = i;
                        break;
                    }
                }

                _folderSwitchSelectedIndex = targetIndex >= 0
                    ? targetIndex
                    : GetFolderSwitchDefaultSelectionIndex(_folderSwitchEntries);
            }
            else
            {
                _folderSwitchSelectedIndex = GetFolderSwitchDefaultSelectionIndex(_folderSwitchEntries);
            }

            _folderSwitchWindowStart = 0;
            RefreshFolderSwitchVisibleItems();
        }

        private void EnsureFolderSwitchSelectionVisible()
        {
            if (_folderSwitchEntries.Count == 0)
            {
                _folderSwitchWindowStart = 0;
                return;
            }

            var total = _folderSwitchEntries.Count;
            var windowSize = Math.Min(FolderSwitchMaxVisibleItems, total);

            if (_folderSwitchSelectedIndex < _folderSwitchWindowStart)
            {
                _folderSwitchWindowStart = _folderSwitchSelectedIndex;
            }
            else if (_folderSwitchSelectedIndex >= _folderSwitchWindowStart + windowSize)
            {
                _folderSwitchWindowStart = _folderSwitchSelectedIndex - (windowSize - 1);
            }

            _folderSwitchWindowStart = Math.Clamp(_folderSwitchWindowStart, 0, Math.Max(0, total - windowSize));
        }

        private void RefreshFolderSwitchVisibleItems()
        {
            _folderSwitchVisibleEntries.Clear();

            if (_folderSwitchEntries.Count == 0)
            {
                FolderSwitchMoreLeft.Visibility = Visibility.Collapsed;
                FolderSwitchMoreRight.Visibility = Visibility.Collapsed;
                return;
            }

            EnsureFolderSwitchSelectionVisible();

            var total = _folderSwitchEntries.Count;
            var windowSize = Math.Min(FolderSwitchMaxVisibleItems, total);
            var windowEndExclusive = Math.Min(total, _folderSwitchWindowStart + windowSize);

            for (var i = _folderSwitchWindowStart; i < windowEndExclusive; i++)
            {
                var entry = _folderSwitchEntries[i];
                _folderSwitchVisibleEntries.Add(entry);
                EnsureFolderSwitchCoverThumbnail(entry);
            }

            FolderSwitchMoreLeft.Visibility = _folderSwitchWindowStart > 0 ? Visibility.Visible : Visibility.Collapsed;
            FolderSwitchMoreRight.Visibility = windowEndExclusive < total ? Visibility.Visible : Visibility.Collapsed;

            FolderSwitchListBox.SelectedIndex = Math.Clamp(_folderSwitchSelectedIndex - _folderSwitchWindowStart, 0, windowSize - 1);
        }

        private void EnsureFolderSwitchCoverThumbnail(FolderSwitchEntry entry)
        {
            if (_folderSwitchThumbnailCts == null || _folderSwitchThumbnailCts.IsCancellationRequested)
            {
                return;
            }

            if (entry.CoverThumbnail != null || entry.IsCoverLoading)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(entry.CoverPath) || !File.Exists(entry.CoverPath))
            {
                return;
            }

            _ = LoadFolderSwitchCoverThumbnailAsync(entry, _folderSwitchThumbnailCts.Token);
        }

        private async Task LoadFolderSwitchCoverThumbnailAsync(FolderSwitchEntry entry, CancellationToken token)
        {
            entry.IsCoverLoading = true;
            try
            {
                var coverPath = entry.CoverPath;
                if (string.IsNullOrWhiteSpace(coverPath) || !File.Exists(coverPath))
                {
                    return;
                }

                var imageInfo = ImageInfo.FromFile(coverPath);
                var thumbnail = await _folderSwitchImageService.LoadThumbnailAsync(imageInfo, GetFolderSwitchCoverSize(), token);
                if (thumbnail != null && !token.IsCancellationRequested)
                {
                    entry.CoverThumbnail = thumbnail;
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
            }
            finally
            {
                entry.IsCoverLoading = false;
            }
        }

        private static List<FolderSwitchEntry> BuildFolderSwitchEntries(string baseDirectory)
        {
            var entries = new List<FolderSwitchEntry>();

            try
            {
                var parent = Directory.GetParent(baseDirectory)?.FullName;
                if (!string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent))
                {
                    entries.Add(new FolderSwitchEntry(parent, GetFolderDisplayName(parent), exists: true, isParent: true, coverPath: null));
                }
            }
            catch
            {
            }

            IEnumerable<string> subFolders;
            try
            {
                subFolders = Directory.EnumerateDirectories(baseDirectory);
            }
            catch
            {
                subFolders = Enumerable.Empty<string>();
            }

            foreach (var folderPath in subFolders
                         .Select(p => new { Path = p, Name = GetFolderDisplayName(p) })
                         .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                         .ThenBy(x => x.Path, StringComparer.CurrentCultureIgnoreCase)
                         .Select(x => x.Path))
            {
                entries.Add(new FolderSwitchEntry(folderPath, GetFolderDisplayName(folderPath), exists: true, isParent: false, coverPath: null));
            }

            return entries;
        }

        private List<FolderSwitchEntry> BuildFavoriteFolderSwitchEntries()
        {
            var entries = new List<FolderSwitchEntry>();
            var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var comparer = new NaturalStringComparer();
            var favoriteImages = ViewModel.Settings.Bookmarks
                .Where(b => b.Type == BookmarkType.Image && !string.IsNullOrWhiteSpace(b.FilePath))
                .Select(b => TryResolveFavoriteImagePath(b.FilePath))
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(path => path!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(File.Exists)
                .ToList();

            foreach (var bookmark in ViewModel.Settings.Bookmarks
                         .Where(b => b.Type == BookmarkType.Folder && !string.IsNullOrWhiteSpace(b.FilePath))
                         .OrderByDescending(b => b.CreatedAt))
            {
                var folderPath = bookmark.FilePath;
                if (!unique.Add(folderPath))
                {
                    continue;
                }

                var displayName = string.IsNullOrWhiteSpace(bookmark.Name)
                    ? GetFolderDisplayName(folderPath)
                    : bookmark.Name;
                var exists = Directory.Exists(folderPath) || File.Exists(folderPath);
                var coverPath = favoriteImages
                    .Where(path => IsPathUnderFolder(path, folderPath))
                    .OrderBy(path => GetFolderRelativePath(folderPath, path), comparer)
                    .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();
                entries.Add(new FolderSwitchEntry(folderPath, displayName, exists, isParent: false, coverPath));
            }

            return entries;
        }

        private static string? TryResolveFavoriteImagePath(string bookmarkKey)
        {
            if (string.IsNullOrWhiteSpace(bookmarkKey))
            {
                return null;
            }

            if (bookmarkKey.StartsWith("pdf:", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (bookmarkKey.StartsWith("zip:", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return bookmarkKey;
        }

        private static bool IsPathUnderFolder(string filePath, string folderPath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(folderPath))
            {
                return false;
            }

            try
            {
                var itemPath = Path.GetFullPath(filePath);
                var folderFullPath = Path.GetFullPath(folderPath);
                if (!folderFullPath.EndsWith(Path.DirectorySeparatorChar))
                {
                    folderFullPath += Path.DirectorySeparatorChar;
                }

                return itemPath.StartsWith(folderFullPath, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static string GetFolderRelativePath(string folderPath, string filePath)
        {
            if (string.IsNullOrWhiteSpace(folderPath))
            {
                return filePath;
            }

            try
            {
                return Path.GetRelativePath(folderPath, filePath);
            }
            catch
            {
                return filePath;
            }
        }

        private int GetFavoriteFolderSelectionIndex(List<FolderSwitchEntry> entries)
        {
            if (entries.Count == 0)
            {
                return 0;
            }

            if (TryGetFolderSwitchBaseDirectory(out var currentFolder))
            {
                var index = entries.FindIndex(entry =>
                    string.Equals(entry.FullPath, currentFolder, StringComparison.OrdinalIgnoreCase));
                if (index >= 0)
                {
                    return index;
                }
            }

            var firstExisting = entries.FindIndex(entry => entry.Exists);
            return firstExisting >= 0 ? firstExisting : 0;
        }

        private bool TryGetFolderSwitchBaseDirectory(out string baseDirectory)
        {
            baseDirectory = string.Empty;

            if (!string.IsNullOrWhiteSpace(ViewModel.CurrentFolderPath))
            {
                if (Directory.Exists(ViewModel.CurrentFolderPath))
                {
                    baseDirectory = ViewModel.CurrentFolderPath;
                    return true;
                }

                if (File.Exists(ViewModel.CurrentFolderPath))
                {
                    baseDirectory = ViewModel.CurrentFolderPath;
                    return true;
                }
            }

            var currentImagePath = ViewModel.CurrentImage?.FilePath;
            if (!string.IsNullOrWhiteSpace(currentImagePath))
            {
                var dir = Path.GetDirectoryName(currentImagePath);
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                {
                    baseDirectory = dir;
                    return true;
                }
            }

            return false;
        }

        private static string GetFolderDisplayName(string fullPath)
        {
            var normalized = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var name = Path.GetFileName(normalized);
            return string.IsNullOrWhiteSpace(name) ? fullPath : name;
        }

        private void Window_Activated(object sender, EventArgs e)
        {
            if (!_hasLoggedFirstActivation)
            {
                _hasLoggedFirstActivation = true;
                StartupTrace.Log("Window_Activated（第一次）");
            }
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(ApplyEnglishInputModeForWindow));
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(async () =>
            {
                await Task.Delay(150);
                if (IsActive)
                {
                    ApplyEnglishInputModeForWindow();
                }
            }));
        }

        private void Window_Deactivated(object sender, EventArgs e)
        {
            CloseFolderSwitchOverlay();
        }

        private void Window_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (_isDraggingMaximizedWindow && e.LeftButton == MouseButtonState.Pressed)
            {
                Point currentMousePosition = e.GetPosition(this);

                double deltaX = currentMousePosition.X - _dragStartMousePosition.X;
                double deltaY = currentMousePosition.Y - _dragStartMousePosition.Y;

                if (Math.Abs(deltaX) > 5 || Math.Abs(deltaY) > 5)
                {
                    RestoreAndDragMaximizedWindow(currentMousePosition);
                }
                return;
            }

            if (_isNormalWindowDragging && e.LeftButton == MouseButtonState.Pressed && WindowState == WindowState.Normal)
            {
                var screenPoint = PointToScreen(e.GetPosition(this));
                var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)screenPoint.X, (int)screenPoint.Y));

                if (screenPoint.Y <= screen.WorkingArea.Top + 5)
                {
                    WindowState = WindowState.Maximized;
                    UpdateMaximizeGlyph();
                    _isNormalWindowDragging = false;
                }
            }

            ShowCursor();

            if (ViewModel.IsSlideShowActive)
            {
                RestartCursorHideTimer();
            }
            else
            {
                _cursorHideTimer.Stop();
            }

            if (ViewModel.IsFullScreen)
            {
                HandleFullScreenBarVisibility(e.GetPosition(this));
            }
        }

        private void HandleFullScreenBarVisibility(Point mousePos)
        {
            bool shouldShow = false;

            if (ViewModel.IsMangaMode && ViewModel.Settings.ShowSidebarInMangaFullScreen)
            {
                shouldShow = mousePos.X <= FullScreenBarTriggerZone;

                if (_isFullScreenBarVisible && mousePos.X <= ViewModel.Settings.SidebarWidth)
                {
                    shouldShow = true;
                }

                if (shouldShow)
                {
                    ShowFullScreenSidebar();
                }
                else if (_isFullScreenBarVisible)
                {
                    StartFullScreenBarHideTimer();
                }
            }
            else if (!ViewModel.IsMangaMode && ViewModel.Settings.ShowBottomBarInFullScreen)
            {
                var useSideLayout = ViewModel.IsSingleMode &&
                                    ViewModel.Settings.SingleModeBarLayout == SingleDoubleBarLayout.Side ||
                                    ViewModel.IsDoublePage &&
                                    ViewModel.Settings.DoublePageBarLayout == SingleDoubleBarLayout.Side;

                if (useSideLayout)
                {
                    shouldShow = mousePos.X <= FullScreenBarTriggerZone;

                    if (_isFullScreenBarVisible && mousePos.X <= ViewModel.Settings.SidebarWidth)
                    {
                        shouldShow = true;
                    }

                    if (shouldShow)
                    {
                        ShowFullScreenSidebar();
                    }
                    else if (_isFullScreenBarVisible)
                    {
                        StartFullScreenBarHideTimer();
                    }
                }
                else
                {
                    shouldShow = mousePos.Y >= ActualHeight - FullScreenBarTriggerZone;

                    if (_isFullScreenBarVisible && mousePos.Y >= ActualHeight - ViewModel.Settings.BottomBarHeight)
                    {
                        shouldShow = true;
                    }

                    if (shouldShow)
                    {
                        ShowFullScreenBottomBar();
                    }
                    else if (_isFullScreenBarVisible)
                    {
                        StartFullScreenBarHideTimer();
                    }
                }
            }
        }
        private void ShowFullScreenBottomBar()
        {
            _fullScreenBarHideTimer.Stop();
            _isFullScreenBarVisible = true;

            FullScreenBottomBar.IsHitTestVisible = true;

            var animation = new DoubleAnimation
            {
                To = 1,
                Duration = TimeSpan.FromMilliseconds(200),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            FullScreenBottomBar.BeginAnimation(OpacityProperty, animation);
        }

        private void ShowFullScreenSidebar()
        {
            _fullScreenBarHideTimer.Stop();
            _isFullScreenBarVisible = true;

            FullScreenSidebar.IsHitTestVisible = true;

            var animation = new DoubleAnimation
            {
                To = 1,
                Duration = TimeSpan.FromMilliseconds(200),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            FullScreenSidebar.BeginAnimation(OpacityProperty, animation);
        }

        private void StartFullScreenBarHideTimer()
        {
            _fullScreenBarHideTimer.Stop();
            _fullScreenBarHideTimer.Start();
        }

        private void FullScreenBarHideTimer_Tick(object? sender, EventArgs e)
        {
            _fullScreenBarHideTimer.Stop();
            HideFullScreenBars();
        }

        private void HideFullScreenBars()
        {
            _isFullScreenBarVisible = false;

            var animation = new DoubleAnimation
            {
                To = 0,
                Duration = TimeSpan.FromMilliseconds(300),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
            };

            animation.Completed += (s, e) =>
            {
                FullScreenBottomBar.IsHitTestVisible = false;
                FullScreenSidebar.IsHitTestVisible = false;
            };

            FullScreenBottomBar.BeginAnimation(OpacityProperty, animation);
            FullScreenSidebar.BeginAnimation(OpacityProperty, animation);
        }

        private bool IsMouseOverThumbnailBar(Point mousePos)
        {
            if (BottomThumbnailBar.Visibility == Visibility.Visible)
            {
                var barTop = ActualHeight - ViewModel.Settings.BottomBarHeight;
                if (mousePos.Y >= barTop)
                    return true;
            }

            if (FullScreenBottomBar.Visibility == Visibility.Visible &&
                FullScreenBottomBar.Opacity > 0 &&
                FullScreenBottomBar.IsHitTestVisible)
            {
                var barTop = ActualHeight - ViewModel.Settings.BottomBarHeight;
                if (mousePos.Y >= barTop)
                    return true;
            }

            if (MangaSidebar.Visibility == Visibility.Visible)
            {
                if (mousePos.X <= ViewModel.Settings.SidebarWidth)
                    return true;
            }

            if (FullScreenSidebar.Visibility == Visibility.Visible &&
                FullScreenSidebar.Opacity > 0 &&
                FullScreenSidebar.IsHitTestVisible)
            {
                if (mousePos.X <= ViewModel.Settings.SidebarWidth)
                    return true;
            }

            return false;
        }
        private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            StopMangaMiddleAutoScroll();

            var mousePos = e.GetPosition(this);
            if (IsMouseOverThumbnailBar(mousePos))
            {
                return;
            }

            bool ctrlPressed = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);

            if (ctrlPressed)
            {
                if (ViewModel.ShowWaterfallView)
                {
                    WaterfallViewControl?.HandleZoomWithMouseWheel(e);
                }
                else if (ViewModel.IsMangaMode)
                {
                    PauseMangaAutoScrollForUserInteraction();
                    HandleMangaZoomWithMouseWheel(e);
                }
                else
                {
                    HandleZoomWithMouseWheel(e);
                }
                e.Handled = true;
                return;
            }

            if (ViewModel.Settings.ScrollWheelBehavior == ScrollWheelBehavior.Navigate)
            {
                if (!ViewModel.IsMangaMode && !ViewModel.ShowWaterfallView)
                {
                    ViewModel.HandleMouseWheel(e.Delta, ctrlPressed);
                    e.Handled = true;
                }
                else if (ViewModel.ShowWaterfallView)
                {
                    _waterfallSmoothScroll ??= new SmoothScrollHelper(() => WaterfallViewControl?.ScrollViewer);
                    e.Handled = TrySmoothScroll(_waterfallSmoothScroll, e.Delta);
                }
                else if (ViewModel.IsMangaMode)
                {
                    PauseMangaAutoScrollForUserInteraction();
                    _mangaSmoothScroll ??= new SmoothScrollHelper(TryGetMangaScrollViewer);
                    e.Handled = TrySmoothScroll(_mangaSmoothScroll, e.Delta);
                }
            }
            else if (ViewModel.Settings.ScrollWheelBehavior == ScrollWheelBehavior.Zoom)
            {
                if (ViewModel.ShowWaterfallView)
                {
                    WaterfallViewControl?.HandleZoomWithMouseWheel(e);
                }
                else if (ViewModel.IsMangaMode)
                {
                    PauseMangaAutoScrollForUserInteraction();
                    HandleMangaZoomWithMouseWheel(e);
                }
                else
                {
                    HandleZoomWithMouseWheel(e);
                }
                e.Handled = true;
            }
        }
        private void CursorHideTimer_Tick(object? sender, EventArgs e)
        {
            if (!ViewModel.IsSlideShowActive)
            {
                _cursorHideTimer.Stop();
                ShowCursor();
                return;
            }

            HideCursor();
        }

        private void RestartCursorHideTimer()
        {
            _cursorHideTimer.Stop();
            _cursorHideTimer.Start();
        }

        private void HideCursor()
        {
            if (_isCursorHidden)
                return;

            Mouse.OverrideCursor = System.Windows.Input.Cursors.None;
            _isCursorHidden = true;
        }

        private void ShowCursor()
        {
            if (!_isCursorHidden)
                return;

            Mouse.OverrideCursor = null;
            _isCursorHidden = false;
        }
        private void Window_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            StopMangaMiddleAutoScroll();

            var mousePos = e.GetPosition(this);
            if (IsMouseOverThumbnailBar(mousePos))
            {
                return;
            }

            bool ctrlPressed = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);

            if (ViewModel.ShowWaterfallView)
            {
                if (ctrlPressed)
                {
                    WaterfallViewControl?.HandleZoomWithMouseWheel(e);
                    e.Handled = true;
                }
                return;
            }

            bool forceZoom = ctrlPressed || ViewModel.Settings.ScrollWheelBehavior == ScrollWheelBehavior.Zoom;

            if (forceZoom)
            {
                if (ViewModel.IsMangaMode)
                {
                    PauseMangaAutoScrollForUserInteraction();
                    HandleMangaZoomWithMouseWheel(e);
                }
                else
                {
                    HandleZoomWithMouseWheel(e);
                }
                e.Handled = true;
            }
            else
            {
                ViewModel.HandleMouseWheel(e.Delta, ctrlPressed);
                e.Handled = true;
            }
        }

        private void HandleZoomWithMouseWheel(MouseWheelEventArgs e)
        {
            const double ZOOM_FACTOR = 0.1;
            const double MIN_ZOOM = 0.1;
            const double MAX_ZOOM = 10.0;

            if (ViewModel.DisplayImage == null)
                return;

            Point mousePos = e.GetPosition(ImageScrollViewer);

            double mouseContentX = ImageScrollViewer.HorizontalOffset + mousePos.X;
            double mouseContentY = ImageScrollViewer.VerticalOffset + mousePos.Y;

            double currentZoom = ViewModel.ZoomLevel;

            if (ViewModel.Settings.SmoothScrollEnabled && currentZoom > 0)
            {
                SmoothZoomImage(e.Delta, mousePos, new Point(mouseContentX / currentZoom, mouseContentY / currentZoom));
                return;
            }

            double delta = e.Delta > 0 ? ZOOM_FACTOR : -ZOOM_FACTOR;
            double newZoom = currentZoom * (1 + delta);
            newZoom = Math.Max(MIN_ZOOM, Math.Min(MAX_ZOOM, newZoom));

            if (Math.Abs(newZoom - currentZoom) < 0.001)
                return;

            double zoomRatio = newZoom / currentZoom;

            _isManualZooming = true;
            try
            {
                ViewModel.FitToWindow = false;
                ViewModel.ZoomLevel = newZoom;

                ImageScrollViewer.UpdateLayout();

                double newOffsetX = mouseContentX * zoomRatio - mousePos.X;
                double newOffsetY = mouseContentY * zoomRatio - mousePos.Y;

                newOffsetX = Math.Max(0, Math.Min(newOffsetX, ImageScrollViewer.ScrollableWidth));
                newOffsetY = Math.Max(0, Math.Min(newOffsetY, ImageScrollViewer.ScrollableHeight));

                ImageScrollViewer.ScrollToHorizontalOffset(newOffsetX);
                ImageScrollViewer.ScrollToVerticalOffset(newOffsetY);
                SchedulePdfRenderTargetUpdate();
            }
            finally
            {
                _isManualZooming = false;
            }
        }

        private bool TrySmoothScroll(SmoothScrollHelper helper, int wheelDelta)
        {
            var settings = ViewModel.Settings;
            if (!settings.SmoothScrollEnabled)
            {
                return false;
            }

            helper.Mode = settings.SmoothScrollMode;
            helper.DurationMs = settings.SmoothScrollDurationMs;
            return helper.HandleWheel(wheelDelta);
        }

        private void SmoothZoomImage(int wheelDelta, Point anchorViewport, Point anchorContent)
        {
            const double ZoomStepPerNotch = 0.1;

            _imageZoomAnimator ??= new SmoothValueAnimator(
                () => ViewModel.ZoomLevel,
                ApplyImageZoomAtAnchor,
                () => (ImageZoomMin, ImageZoomMax),
                externalChangeTolerance: 0.0005);
            _imageZoomAnimator.Mode = ViewModel.Settings.SmoothScrollMode;
            _imageZoomAnimator.DurationMs = ViewModel.Settings.SmoothScrollDurationMs;

            _zoomAnchorViewport = anchorViewport;
            _zoomAnchorContent = anchorContent;

            var notches = wheelDelta / (double)Mouse.MouseWheelDeltaForOneLine;
            var isFine = Math.Abs(wheelDelta) < Mouse.MouseWheelDeltaForOneLine;
            var factor = isFine ? 1 + ZoomStepPerNotch * notches : 1 + ZoomStepPerNotch * Math.Sign(wheelDelta);
            var baseZoom = _imageZoomAnimator.Target;
            var target = Math.Clamp(baseZoom * factor, ImageZoomMin, ImageZoomMax);
            if (Math.Abs(target - baseZoom) < 0.0001)
            {
                return;
            }

            if (isFine)
            {
                _imageZoomAnimator.JumpBy(target - baseZoom);
            }
            else
            {
                _imageZoomAnimator.AnimateTo(target);
            }
        }

        private void ApplyImageZoomAtAnchor(double zoom)
        {
            _isManualZooming = true;
            try
            {
                ViewModel.FitToWindow = false;
                ViewModel.ZoomLevel = zoom;

                ImageScrollViewer.UpdateLayout();

                var offsetX = _zoomAnchorContent.X * zoom - _zoomAnchorViewport.X;
                var offsetY = _zoomAnchorContent.Y * zoom - _zoomAnchorViewport.Y;
                ImageScrollViewer.ScrollToHorizontalOffset(Math.Clamp(offsetX, 0, Math.Max(0, ImageScrollViewer.ScrollableWidth)));
                ImageScrollViewer.ScrollToVerticalOffset(Math.Clamp(offsetY, 0, Math.Max(0, ImageScrollViewer.ScrollableHeight)));
                SchedulePdfRenderTargetUpdate();
            }
            finally
            {
                _isManualZooming = false;
            }
        }

        private async void Window_Drop(object sender, System.Windows.DragEventArgs e)
        {
            if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
            {
                var files = (string[])e.Data.GetData(System.Windows.DataFormats.FileDrop);
                await ViewModel.HandleFileDrop(files);
            }
        }

        private void Window_DragEnter(object sender, System.Windows.DragEventArgs e)
        {
            if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
            {
                e.Effects = System.Windows.DragDropEffects.Copy;
            }
            else
            {
                e.Effects = System.Windows.DragDropEffects.None;
            }
        }

        private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(MainViewModel.DisplayImage):
                case nameof(MainViewModel.SecondDisplayImage):
                case nameof(MainViewModel.ZoomLevel):
                case nameof(MainViewModel.CurrentViewMode):
                    UpdateSharpenEffect();
                    break;
                case nameof(MainViewModel.CurrentImage):
                    UpdateWindowTitle();
                    break;
            }

            if (StartupTrace.IsActive)
            {
                switch (e.PropertyName)
                {
                    case nameof(MainViewModel.DisplayImage) when ViewModel.DisplayImage is { } shown:
                        StartupTrace.Log($"DisplayImage 設定：{shown.PixelWidth}x{shown.PixelHeight}px，DIP {GetImageDipWidth(shown):F0}x{GetImageDipHeight(shown):F0}");
                        break;
                    case nameof(MainViewModel.ZoomLevel):
                        StartupTrace.Log($"ZoomLevel = {ViewModel.ZoomLevel:F4}（檢視區 {ImageScrollViewer.ActualWidth:F0}x{ImageScrollViewer.ActualHeight:F0}）");
                        break;
                    case nameof(MainViewModel.FitToWindow):
                        StartupTrace.Log($"FitToWindow = {ViewModel.FitToWindow}");
                        break;
                }
            }

            switch (e.PropertyName)
            {
                case nameof(MainViewModel.IsFullScreen):
                    HandleFullScreenChange();
                    break;
                case nameof(MainViewModel.DisplayImage):
                    if (ViewModel.IsResolutionUpgradeInProgress)
                    {
                        break;
                    }
                    StartImageFadeIn();
                    ApplyPendingMangaInitialAlign();
                    SchedulePdfRenderTargetUpdate();
                    ApplyFitToWindowNow();
                    goto case nameof(MainViewModel.FitToWindow);
                case nameof(MainViewModel.SecondDisplayImage):
                    if (ViewModel.IsResolutionUpgradeInProgress)
                    {
                        break;
                    }
                    StartImageFadeIn();
                    ApplyFitToWindowNow();
                    goto case nameof(MainViewModel.FitToWindow);
                case nameof(MainViewModel.CurrentViewMode):
                    SchedulePdfRenderTargetUpdate();
                    if (ViewModel.IsMangaMode)
                    {
                        _mangaNeedsInitialAlign = true;
                        UpdateMangaPageWidth();
                        ApplyPendingMangaInitialAlign();
                    }
                    goto case nameof(MainViewModel.FitToWindow);
                case nameof(MainViewModel.Images):
                    AttachMangaItems(ViewModel.Images);
                    break;
                case nameof(MainViewModel.MangaZoomLevel):
                    OnMangaZoomLevelChanged();
                    break;
                case nameof(MainViewModel.FitToWindow):
                case nameof(MainViewModel.ZoomLevel):
                    RequestFullResolutionIfZoomedIn();
                    if (!_isManualZooming)
                    {
                        ScheduleFitToWindowUpdate();
                    }
                    SchedulePdfRenderTargetUpdate();
                    break;
                case nameof(MainViewModel.CurrentIndex):
                    SchedulePdfRenderTargetUpdate();
                    if (!ViewModel.IsMangaIndexFromScroll && ViewModel.IsMangaMode && ViewModel.CurrentIndex >= 0)
                    {
                        RequestAlignMangaPage(ViewModel.CurrentIndex,
                            ViewModel.TakeMangaReadingRatio(ViewModel.CurrentIndex));
                    }
                    break;
                case nameof(MainViewModel.IsSlideShowActive):
                    HandleSlideShowChange();
                    break;
                case nameof(MainViewModel.IsMangaAutoScrollActive):
                    HandleMangaAutoScrollChange();
                    break;
                case nameof(MainViewModel.IsRenamingFileName):
                    if (ViewModel.IsRenamingFileName && _isFolderSwitchOpen)
                    {
                        CloseFolderSwitchOverlay();
                    }
                    break;
            }
        }

        private void HandleFullScreenChange()
        {
            if (ViewModel.IsFullScreen)
            {
                EnterFullScreen();
            }
            else
            {
                ExitFullScreen();
            }
        }
        private void ToggleFullScreen()
        {
            ViewModel.IsFullScreen = !ViewModel.IsFullScreen;
        }

        private void HandleSlideShowChange()
        {
            if (ViewModel.IsSlideShowActive)
            {
                ShowCursor();
                RestartCursorHideTimer();
            }
            else
            {
                _cursorHideTimer.Stop();
                ShowCursor();
            }
        }

        private void HandleMangaAutoScrollChange()
        {
            if (ViewModel.IsMangaAutoScrollActive)
            {
                StopMangaMiddleAutoScroll();
                _lastMangaAutoScrollTickUtc = DateTime.UtcNow;
                _mangaAutoScrollTimer.Start();
                ShowMangaAutoScrollSpeed();
            }
            else
            {
                _mangaAutoScrollTimer.Stop();
            }
        }

        private void MangaAutoScrollTimer_Tick(object? sender, EventArgs e)
        {
            if (!ViewModel.IsMangaAutoScrollActive)
            {
                _mangaAutoScrollTimer.Stop();
                return;
            }

            if (!ViewModel.IsMangaMode || ViewModel.ShowWaterfallView || ViewModel.Images.Count == 0)
            {
                ViewModel.StopMangaAutoScroll();
                return;
            }

            if (!MangaScrollViewer.IsLoaded || !MangaScrollViewer.IsVisible)
            {
                _lastMangaAutoScrollTickUtc = DateTime.UtcNow;
                return;
            }

            if (MangaScrollViewer.ScrollableHeight <= 0 ||
                MangaScrollViewer.VerticalOffset >= MangaScrollViewer.ScrollableHeight - 0.5)
            {
                MangaScrollViewer.ScrollToVerticalOffset(MangaScrollViewer.ScrollableHeight);
                ViewModel.StopMangaAutoScroll("已到達底部，漫畫自動滾動已停止");
                return;
            }

            var now = DateTime.UtcNow;
            var elapsedSeconds = Math.Clamp((now - _lastMangaAutoScrollTickUtc).TotalSeconds, 0, 0.1);
            _lastMangaAutoScrollTickUtc = now;

            var speed = Math.Clamp(ViewModel.Settings.MangaAutoScrollSpeed, 20, 2000) *
                        Math.Clamp(ViewModel.MangaZoomLevel, MangaZoomMin, MangaZoomMax);
            var targetOffset = MangaScrollViewer.VerticalOffset + speed * elapsedSeconds;
            targetOffset = Math.Min(targetOffset, MangaScrollViewer.ScrollableHeight);

            MangaScrollViewer.ScrollToVerticalOffset(targetOffset);

            if (targetOffset >= MangaScrollViewer.ScrollableHeight - 0.5)
            {
                ViewModel.StopMangaAutoScroll("已到達底部，漫畫自動滾動已停止");
            }
        }

        private void PauseMangaAutoScrollForUserInteraction()
        {
            if (!ViewModel.IsMangaAutoScrollActive)
            {
                return;
            }

            ViewModel.StopMangaAutoScroll("漫畫自動滾動已暫停");
        }

        private void StartMangaMiddleAutoScroll(Point anchor)
        {
            if (!ViewModel.IsMangaMode || ViewModel.ShowWaterfallView)
            {
                return;
            }

            PauseMangaAutoScrollForUserInteraction();
            _mangaMiddleAutoScrollAnchor = anchor;
            _lastMangaMiddleAutoScrollTickUtc = DateTime.UtcNow;
            _isMangaMiddleAutoScrolling = true;
            Mouse.OverrideCursor = System.Windows.Input.Cursors.ScrollNS;
            _mangaMiddleAutoScrollTimer.Start();
            ViewModel.StatusMessage = "漫畫中鍵自動滾動已開啟";
        }

        private void StopMangaMiddleAutoScroll(string? statusMessage = null)
        {
            if (!_isMangaMiddleAutoScrolling)
            {
                return;
            }

            _isMangaMiddleAutoScrolling = false;
            _mangaMiddleAutoScrollTimer.Stop();
            Mouse.OverrideCursor = _isCursorHidden ? System.Windows.Input.Cursors.None : null;
            if (!string.IsNullOrWhiteSpace(statusMessage))
            {
                ViewModel.StatusMessage = statusMessage;
            }
        }

        private void MangaMiddleAutoScrollTimer_Tick(object? sender, EventArgs e)
        {
            if (!_isMangaMiddleAutoScrolling)
            {
                _mangaMiddleAutoScrollTimer.Stop();
                return;
            }

            var mangaScrollViewer = TryGetMangaScrollViewer();
            if (mangaScrollViewer == null ||
                !mangaScrollViewer.IsLoaded ||
                !mangaScrollViewer.IsVisible ||
                !ViewModel.IsMangaMode ||
                ViewModel.ShowWaterfallView)
            {
                StopMangaMiddleAutoScroll();
                return;
            }

            if (mangaScrollViewer.ScrollableHeight <= 0)
            {
                StopMangaMiddleAutoScroll();
                return;
            }

            var now = DateTime.UtcNow;
            var elapsedSeconds = Math.Clamp((now - _lastMangaMiddleAutoScrollTickUtc).TotalSeconds, 0, 0.1);
            _lastMangaMiddleAutoScrollTickUtc = now;

            var current = Mouse.GetPosition(mangaScrollViewer);
            var delta = current.Y - _mangaMiddleAutoScrollAnchor.Y;
            var distance = Math.Abs(delta);
            if (distance <= MangaMiddleAutoScrollDeadZone)
            {
                return;
            }

            var speed = Math.Sign(delta) * Math.Min(
                MangaMiddleAutoScrollMaxSpeed,
                (distance - MangaMiddleAutoScrollDeadZone) * MangaMiddleAutoScrollSpeedFactor);
            var targetOffset = mangaScrollViewer.VerticalOffset + speed * elapsedSeconds;
            targetOffset = Math.Max(0, Math.Min(targetOffset, mangaScrollViewer.ScrollableHeight));

            if (Math.Abs(targetOffset - mangaScrollViewer.VerticalOffset) < 0.01)
            {
                StopMangaMiddleAutoScroll();
                return;
            }

            mangaScrollViewer.ScrollToVerticalOffset(targetOffset);
        }

        private void EnterFullScreen()
        {
            _previousWindowState = WindowState;
            _previousWindowStyle = WindowStyle;
            _previousResizeMode = ResizeMode;
            _previousTopmost = Topmost;

            if (WindowState == WindowState.Normal)
            {
                _previousLeft = Left;
                _previousTop = Top;
                _previousWidth = Width;
                _previousHeight = Height;
            }
            else
            {
                _previousLeft = RestoreBounds.Left;
                _previousTop = RestoreBounds.Top;
                _previousWidth = RestoreBounds.Width;
                _previousHeight = RestoreBounds.Height;
            }

            _previousShowStatusBar = ViewModel.Settings.ShowStatusBar;
            _previousShowSidebar = ViewModel.Settings.ShowSidebar;
            ViewModel.Settings.ShowStatusBar = false;
            ViewModel.Settings.ShowSidebar = false;

            var currentScreen = GetCurrentScreen();

            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;

            Left = currentScreen.Bounds.Left;
            Top = currentScreen.Bounds.Top;
            Width = currentScreen.Bounds.Width;
            Height = currentScreen.Bounds.Height;

            _isFullScreenBarVisible = false;
            _fullScreenBarHideTimer.Stop();
            FullScreenBottomBar.Opacity = 0;
            FullScreenBottomBar.IsHitTestVisible = false;
            FullScreenSidebar.Opacity = 0;
            FullScreenSidebar.IsHitTestVisible = false;

        }

        private void ExitFullScreen()
        {
            WindowStyle = _previousWindowStyle;
            ResizeMode = _previousResizeMode;
            Topmost = _previousTopmost;

            Left = _previousLeft;
            Top = _previousTop;
            Width = _previousWidth;
            Height = _previousHeight;

            WindowState = _previousWindowState;

            ViewModel.Settings.ShowStatusBar = _previousShowStatusBar;
            ViewModel.Settings.ShowSidebar = _previousShowSidebar;

            _fullScreenBarHideTimer.Stop();
            HideFullScreenBars();
        }
        private Screen GetCurrentScreen()
        {
            var centerX = Left + Width / 2;
            var centerY = Top + Height / 2;
            var centerPoint = new System.Drawing.Point((int)centerX, (int)centerY);

            return Screen.FromPoint(centerPoint);
        }

        private void ImageContainer_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                ToggleFullScreen();
                return;
            }
            _isDragging = true;
            _lastMousePosition = e.GetPosition(ImageScrollViewer);
            ImageContainer.CaptureMouse();
        }
        private void ImageContainer_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            _isDragging = false;
            ImageContainer.ReleaseMouseCapture();
        }
        private void ImageContainer_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (_isDragging && e.LeftButton == MouseButtonState.Pressed)
            {
                var currentPosition = e.GetPosition(ImageScrollViewer);
                var delta = currentPosition - _lastMousePosition;
                ImageScrollViewer.ScrollToHorizontalOffset(ImageScrollViewer.HorizontalOffset - delta.X);
                ImageScrollViewer.ScrollToVerticalOffset(ImageScrollViewer.VerticalOffset - delta.Y);
                _lastMousePosition = currentPosition;
            }
        }
        private void PreviousZone_Click(object sender, MouseButtonEventArgs e)
        {
            if (!_isDragging)
            {
                ViewModel.GoPreviousCommand.Execute(null);
            }
        }
        private void NextZone_Click(object sender, MouseButtonEventArgs e)
        {
            if (!_isDragging)
            {
                ViewModel.GoNextCommand.Execute(null);
            }
        }

        private void ImageScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (StartupTrace.IsActive)
            {
                StartupTrace.Log($"檢視區 SizeChanged {e.PreviousSize.Width:F0}x{e.PreviousSize.Height:F0} → {e.NewSize.Width:F0}x{e.NewSize.Height:F0}（拖曳中={_isInSizeMove}）");
            }

            if (!_isInSizeMove)
            {
                ApplyFitToWindowNow();
            }
            ScheduleFitToWindowUpdate();
            SchedulePdfRenderTargetUpdate();
        }

        private void ApplyFitToWindowNow()
        {
            if (_isManualZooming)
            {
                return;
            }

            UpdateFitToWindowZoom();
        }

        private void RequestFullResolutionIfZoomedIn()
        {
            if (ViewModel.IsMangaMode || ViewModel.FitToWindow ||
                ImageScrollViewer.ActualWidth <= 0)
            {
                return;
            }

            var reduced = ImageService.IsReducedDecode(ViewModel.DisplayImage)
                ? ViewModel.DisplayImage
                : ImageService.IsReducedDecode(ViewModel.SecondDisplayImage)
                    ? ViewModel.SecondDisplayImage
                    : null;
            if (reduced == null)
            {
                return;
            }

            var dipWidth = GetImageDipWidth(reduced);
            if (dipWidth <= 0)
            {
                return;
            }

            var bitmapPixelsPerDip = reduced.PixelWidth / dipWidth;
            var screenPixelsPerDip = ViewModel.ZoomLevel * VisualTreeHelper.GetDpi(this).DpiScaleX;
            if (screenPixelsPerDip > bitmapPixelsPerDip * 1.05)
            {
                _ = ViewModel.EnsureFullResolutionAsync();
            }
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            UpdateSharpenEffect();
            UpdateMangaPageWidth();
        }

        private Effects.SharpenEffect? _mainSharpenEffect;
        private Effects.SharpenEffect? _secondSharpenEffect;

        private void Settings_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(AppSettings.SharpenEnabled):
                case nameof(AppSettings.SharpenStrength):
                case nameof(AppSettings.SharpenScope):
                    UpdateSharpenEffect();
                    break;
                case nameof(AppSettings.MangaGap):
                case nameof(AppSettings.MangaPageWidthPercent):
                    UpdateMangaPageWidth();
                    break;
            }
        }

        private void SharpenEffect_ShaderFailed(object? sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                UpdateSharpenEffect();
                ViewModel.StatusMessage = "銳化已停用：顯示卡不支援銳化著色器";
            }));
        }

        private void UpdateSharpenEffect()
        {
            var settings = ViewModel.Settings;
            var enabled = settings.SharpenEnabled && Effects.SharpenEffect.IsAvailable;
            var dpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;

            ApplySharpen(MainImage, ViewModel.DisplayImage, ref _mainSharpenEffect, enabled, dpiScale);
            ApplySharpen(SecondImageControl, ViewModel.SecondDisplayImage, ref _secondSharpenEffect,
                enabled && ViewModel.CurrentViewMode == ViewMode.DoublePage, dpiScale);
        }

        private void ApplySharpen(
            System.Windows.Controls.Image target,
            BitmapSource? bitmap,
            ref Effects.SharpenEffect? effect,
            bool enabled,
            double dpiScale)
        {
            var settings = ViewModel.Settings;
            var magnification = bitmap != null ? GetSharpenMagnification(bitmap, dpiScale) : 1.0;
            var apply = enabled && bitmap != null &&
                (settings.SharpenScope == SharpenScope.Always || magnification > 1.01);

            if (!apply)
            {
                if (target.Effect != null)
                {
                    target.Effect = null;
                }
                return;
            }

            effect ??= Effects.SharpenEffect.TryCreate(settings.SharpenStrength);
            if (effect == null)
            {
                target.Effect = null;
                return;
            }

            effect.Strength = settings.SharpenStrength;
            effect.Radius = bitmap!.PixelWidth > 0
                ? GetImageDipWidth(bitmap) * ViewModel.ZoomLevel * dpiScale / bitmap.PixelWidth
                : 1.0;
            if (!ReferenceEquals(target.Effect, effect))
            {
                target.Effect = effect;
            }
        }

        private double GetSharpenMagnification(BitmapSource bitmap, double dpiScale)
        {
            var (originalWidth, _) = ImageService.GetOriginalPixelSize(bitmap);
            if (originalWidth <= 0)
            {
                return 1.0;
            }

            return GetImageDipWidth(bitmap) * ViewModel.ZoomLevel * dpiScale / originalWidth;
        }

        private void ScheduleFitToWindowUpdate()
        {
            if (_fitToWindowUpdatePending)
            {
                return;
            }

            _fitToWindowUpdatePending = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _fitToWindowUpdatePending = false;
                UpdateFitToWindowZoom();
            }), DispatcherPriority.Background);
        }

        private void SchedulePdfRenderTargetUpdate()
        {
            if (_pdfRenderTargetUpdatePending)
            {
                return;
            }

            _pdfRenderTargetUpdatePending = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _pdfRenderTargetUpdatePending = false;
                UpdatePdfRenderTargetWidth();
            }), DispatcherPriority.Background);
        }

        private void UpdatePdfRenderTargetWidth()
        {
            if (ViewModel.CurrentImage?.SourceKind != ImageSourceKind.PdfPage ||
                ViewModel.IsMangaMode ||
                ViewModel.ShowWaterfallView)
            {
                ViewModel.UpdatePdfRenderTargetWidth(null);
                return;
            }

            var viewportWidth = ImageScrollViewer.ViewportWidth;
            if (viewportWidth <= 0 || !double.IsFinite(viewportWidth))
            {
                viewportWidth = ImageScrollViewer.ActualWidth;
            }

            if (viewportWidth <= 0 || !double.IsFinite(viewportWidth))
            {
                return;
            }

            if (ViewModel.IsDoublePage)
            {
                viewportWidth = Math.Max(1, (viewportWidth - 8) / 2);
            }

            var zoom = Math.Max(1.0, ViewModel.ZoomLevel);
            var targetWidth = (int)Math.Ceiling(viewportWidth * zoom);
            ViewModel.UpdatePdfRenderTargetWidth(targetWidth);
        }
        static double GetImageDipWidth(BitmapSource source)
        {
            if (source == null)
                return 0;

            var dpiX = source.DpiX;
            if (!double.IsFinite(dpiX) || dpiX <= 0)
                dpiX = 96;

            return source.PixelWidth * 96.0 / dpiX;
        }

        static double GetImageDipHeight(BitmapSource source)
        {
            if (source == null)
                return 0;

            var dpiY = source.DpiY;
            if (!double.IsFinite(dpiY) || dpiY <= 0)
                dpiY = 96;

            return source.PixelHeight * 96.0 / dpiY;
        }

        private void UpdateFitToWindowZoom()
        {
            if (ViewModel.IsMangaMode)
                return;
            if (!ViewModel.FitToWindow || ViewModel.DisplayImage == null)
                return;
            var viewportWidth = ImageScrollViewer.ActualWidth - ImageScrollViewer.Padding.Left - ImageScrollViewer.Padding.Right;
            var viewportHeight = ImageScrollViewer.ActualHeight - ImageScrollViewer.Padding.Top - ImageScrollViewer.Padding.Bottom;

            if (viewportWidth <= 0 || viewportHeight <= 0)
                return;

            double imageWidth = GetImageDipWidth(ViewModel.DisplayImage);
            double imageHeight = GetImageDipHeight(ViewModel.DisplayImage);
            if (ViewModel.IsDoublePage && ViewModel.SecondDisplayImage != null)
            {
                imageWidth += GetImageDipWidth(ViewModel.SecondDisplayImage) + 8;
                imageHeight = Math.Max(imageHeight, GetImageDipHeight(ViewModel.SecondDisplayImage));
            }

            if (imageWidth <= 0 || imageHeight <= 0)
                return;
            var scale = Math.Min(viewportWidth / imageWidth, viewportHeight / imageHeight);
            if (double.IsFinite(scale) && scale > 0)
            {
                if (Math.Abs(scale - ViewModel.ZoomLevel) < 0.001)
                {
                    return;
                }

                ViewModel.ZoomLevel = scale;
            }
        }
        private void StartImageFadeIn()
        {
            if (ViewModel.DisplayImage == null && ViewModel.SecondDisplayImage == null)
                return;

            const double startOpacity = 1.0;
            const double durationMs = 140;
            void Fade(UIElement element)
            {
                if (element == null) return;
                element.BeginAnimation(UIElement.OpacityProperty, null);
                element.Opacity = startOpacity;
                var animation = new DoubleAnimation
                {
                    From = startOpacity,
                    To = 1,
                    Duration = TimeSpan.FromMilliseconds(durationMs),
                    EasingFunction = new QuadraticEase()
                };
                element.BeginAnimation(UIElement.OpacityProperty, animation);
            }
            Fade(MainImage);
            Fade(SecondImageControl);
        }

        private void ThumbnailList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var listBox = sender as System.Windows.Controls.ListBox;
            if (listBox == null) return;

            if (listBox.SelectedItem != null)
            {
                listBox.ScrollIntoView(listBox.SelectedItem);
            }

            if (listBox.SelectedIndex >= 0 && listBox.SelectedIndex < ViewModel.Images.Count)
            {
                if (ViewModel.CurrentIndex != listBox.SelectedIndex)
                {
                    ViewModel.CurrentIndex = listBox.SelectedIndex;
                }
            }

            _pendingThumbnailPriorityList = listBox;
            _thumbnailPriorityTimer.Stop();
            _thumbnailPriorityTimer.Start();
        }

        private void ThumbnailList_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            var listBox = sender as System.Windows.Controls.ListBox ??
                          FindVisualParent<System.Windows.Controls.ListBox>(e.OriginalSource as DependencyObject);
            if (listBox == null)
            {
                return;
            }

            _pendingThumbnailPriorityList = listBox;
            _thumbnailPriorityTimer.Stop();
            _thumbnailPriorityTimer.Start();
        }

        private void PrioritizeVisibleThumbnails(System.Windows.Controls.ListBox listBox)
        {
            if (!listBox.IsVisible || ViewModel.Images.Count == 0)
            {
                return;
            }

            var visibleItems = GetVisibleThumbnailItems(listBox);
            if (visibleItems.Count == 0 && listBox.SelectedIndex >= 0 && listBox.SelectedIndex < ViewModel.Images.Count)
            {
                visibleItems = new[] { ViewModel.Images[listBox.SelectedIndex] };
            }

            if (visibleItems.Count > 0)
            {
                ViewModel.PrioritizeThumbnailLoading(visibleItems);
            }
        }

        private IReadOnlyList<ImageInfo> GetVisibleThumbnailItems(System.Windows.Controls.ListBox listBox)
        {
            var scrollViewer = FindVisualChild<ScrollViewer>(listBox);
            if (scrollViewer == null)
            {
                return Array.Empty<ImageInfo>();
            }

            var viewport = new Rect(0, 0, scrollViewer.ViewportWidth, scrollViewer.ViewportHeight);
            var visibleItems = new List<ImageInfo>();
            foreach (var container in FindVisualChildren<System.Windows.Controls.ListBoxItem>(listBox))
            {
                if (container.DataContext is not ImageInfo imageInfo ||
                    !container.IsVisible ||
                    container.RenderSize.Width <= 0 ||
                    container.RenderSize.Height <= 0)
                {
                    continue;
                }

                try
                {
                    var bounds = container.TransformToVisual(scrollViewer)
                        .TransformBounds(new Rect(new Point(0, 0), container.RenderSize));
                    if (bounds.IntersectsWith(viewport))
                    {
                        visibleItems.Add(imageInfo);
                    }
                }
                catch
                {
                }
            }

            return visibleItems;
        }

        private static T? FindVisualParent<T>(DependencyObject? child) where T : DependencyObject
        {
            while (child != null)
            {
                if (child is T found)
                {
                    return found;
                }

                child = VisualTreeHelper.GetParent(child);
            }

            return null;
        }

        private void ThumbnailList_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (sender is not System.Windows.Controls.ListBox listBox)
                return;

            var scrollViewer = FindVisualChild<ScrollViewer>(listBox);
            if (scrollViewer == null)
                return;

            double scrollAmount = e.Delta > 0 ? -60 : 60;
            scrollViewer.ScrollToHorizontalOffset(scrollViewer.HorizontalOffset + scrollAmount);

            e.Handled = true;
        }

        private void BottomThumbnailList_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (sender is not System.Windows.Controls.ListBox listBox)
                return;

            var scrollViewer = FindVisualChild<ScrollViewer>(listBox);
            if (scrollViewer == null)
                return;

            double scrollAmount = e.Delta > 0 ? -240 : 240;

            double newOffset = scrollViewer.HorizontalOffset + scrollAmount;

            newOffset = Math.Max(0, Math.Min(newOffset, scrollViewer.ScrollableWidth));

            scrollViewer.ScrollToHorizontalOffset(newOffset);

            e.Handled = true;
        }

        private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T found)
                    return found;

                var result = FindVisualChild<T>(child);
                if (result != null)
                    return result;
            }
            return null;
        }

        private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T found)
                {
                    yield return found;
                }

                foreach (var descendant in FindVisualChildren<T>(child))
                {
                    yield return descendant;
                }
            }
        }

        private void WaterfallItem_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is not FrameworkElement element || element.Tag is not ImageInfo imageInfo)
                return;

            var index = ViewModel.Images.IndexOf(imageInfo);
            if (index < 0)
                return;

            var modifiers = Keyboard.Modifiers;
            bool ctrlPressed = (modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            bool shiftPressed = (modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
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

            if (ViewModel.IsMangaMode && !ViewModel.ShowWaterfallView)
            {
                PauseMangaAutoScrollForUserInteraction();
                return;
            }

            foreach (var img in ViewModel.Images)
            {
                if (img.IsSelected)
                {
                    img.IsSelected = false;
                }
            }

            ViewModel.SelectFromWaterfallCommand.Execute(index);
        }

        private void WaterfallViewControl_ThumbnailsNeeded(object? sender, IReadOnlyList<Controls.Waterfall.WaterfallThumbnailRequest> requests)
        {
            ViewModel.RequestWaterfallThumbnails(requests);
        }

        private void MangaScrollViewer_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (!ViewModel.IsMangaMode || ViewModel.ShowWaterfallView)
            {
                return;
            }

            if (e.ChangedButton != MouseButton.Middle)
            {
                StopMangaMiddleAutoScroll();
                return;
            }

            if (IsScrollBarSource(e.OriginalSource as DependencyObject))
            {
                return;
            }

            if (_isMangaMiddleAutoScrolling)
            {
                StopMangaMiddleAutoScroll("漫畫中鍵自動滾動已停止");
            }
            else
            {
                var mangaScrollViewer = TryGetMangaScrollViewer();
                if (mangaScrollViewer == null)
                {
                    return;
                }

                StartMangaMiddleAutoScroll(e.GetPosition(mangaScrollViewer));
            }

            e.Handled = true;
        }

        private void MangaScrollViewer_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                PauseMangaAutoScrollForUserInteraction();
                ToggleFullScreen();
                e.Handled = true;
            }
        }
        private void MangaScrollViewer_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                PauseMangaAutoScrollForUserInteraction();
                ToggleFullScreen();
                e.Handled = true;
                ResetMangaDragState();
                return;
            }

            if (!ViewModel.IsMangaMode)
                return;

            PauseMangaAutoScrollForUserInteraction();

            if (IsScrollBarSource(e.OriginalSource as DependencyObject))
                return;

            _isMangaDragPending = true;
            _isMangaDragging = false;
            _mangaDragStartPoint = e.GetPosition(MangaScrollViewer);
            _mangaDragStartOffset = MangaScrollViewer.VerticalOffset;
        }
        private void MangaScrollViewer_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (!_isMangaDragPending)
                return;

            if (e.LeftButton != MouseButtonState.Pressed)
            {
                ResetMangaDragState();
                return;
            }

            var currentPoint = e.GetPosition(MangaScrollViewer);
            var deltaY = currentPoint.Y - _mangaDragStartPoint.Y;

            if (!_isMangaDragging)
            {
                if (Math.Abs(deltaY) < MangaDragThreshold)
                    return;

                _isMangaDragging = true;
                MangaScrollViewer.CaptureMouse();
            }

            var targetOffset = _mangaDragStartOffset - deltaY;
            targetOffset = Math.Max(0, Math.Min(targetOffset, MangaScrollViewer.ScrollableHeight));
            MangaScrollViewer.ScrollToVerticalOffset(targetOffset);

            e.Handled = true;
        }
        private void MangaScrollViewer_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_isMangaDragPending)
                return;

            if (_isMangaDragging)
            {
                e.Handled = true;
            }

            ResetMangaDragState();
        }

        private void ResetMangaDragState()
        {
            _isMangaDragPending = false;
            _isMangaDragging = false;
            if (MangaScrollViewer.IsMouseCaptured)
                MangaScrollViewer.ReleaseMouseCapture();
        }

        private static bool IsScrollBarSource(DependencyObject? source)
        {
            while (source != null)
            {
                if (source is System.Windows.Controls.Primitives.ScrollBar)
                    return true;
                source = VisualTreeHelper.GetParent(source);
            }
            return false;
        }

    }
}
