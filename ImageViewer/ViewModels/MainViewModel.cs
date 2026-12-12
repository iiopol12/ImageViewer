using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ImageViewer.Helpers;
using ImageViewer.Models;
using ImageViewer.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ImageViewer.ViewModels
{

    public partial class MainViewModel : ObservableObject, IDisposable
    {
        private readonly ImageService _imageService;
        private readonly FileWatcherService _fileWatcher;
        private readonly LocalSendService _localSendService;
        private readonly SemaphoreSlim _openPathGate = new(1, 1);
        private readonly DispatcherTimer _slideshowTimer;
        private readonly Random _slideshowRandom = new();
        private List<int>? _slideshowShuffleOrder;
        private int[]? _slideshowShufflePositionByIndex;
        private int _slideshowShufflePosition;

        private CancellationTokenSource? _preloadCts;
        private CancellationTokenSource? _thumbnailCts;
        private CancellationTokenSource? _mangaViewportCts;

        private bool _suppressIndexChangeHandling;
        private bool _suppressReadingPositionSave;
        private readonly DispatcherTimer _settingsSaveTimer;

        private bool _hasSavedViewStateBeforeAnimatedGif;
        private bool _fitToWindowBeforeAnimatedGif;
        private double _zoomLevelBeforeAnimatedGif = 1.0;
        private int _loadCurrentImageRequestId;
        private readonly object _thumbnailPriorityLock = new();
        private HashSet<string> _thumbnailPriorityKeys = new(StringComparer.Ordinal);
        private readonly HashSet<string> _activePriorityThumbnailKeys = new(StringComparer.Ordinal);
        private int? _pdfRenderTargetWidth;

        private const double GcjA = 6378245.0;
        private const double GcjEe = 0.00669342162296594323;
        public MainViewModel()
        {
            Helpers.StartupTrace.Log("MainViewModel 建構開始");
            Settings = AppSettings.LoadForStartup();
            CurrentViewMode = Settings.DefaultViewMode;
            MangaZoomLevel = Math.Clamp(Settings.MangaZoom, 0.1, 5.0);
            Helpers.StartupTrace.Log("MainViewModel 設定載入完成");

            _imageService = new ImageService();
            _imageService.ArchivePasswordCanceled += OnArchivePasswordCanceled;
            _imageService.ArchiveLoadStrategy = Settings.ArchiveLoadStrategy;
            Settings.PropertyChanged += OnSettingsPropertyChanged;
            LanguageManager.Instance.LanguageChanged += OnLanguageChanged;
            PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(PositionText))
                {
                    OnPropertyChanged(nameof(PositionShortText));
                }
            };
            _fileWatcher = new FileWatcherService();
            _localSendService = new LocalSendService(Settings);
            _slideshowTimer = new DispatcherTimer();
            _slideshowTimer.Tick += SlideshowTimer_Tick;
            _settingsSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            _settingsSaveTimer.Tick += (_, _) =>
            {
                _settingsSaveTimer.Stop();
                Settings.Save();
            };

            Helpers.StartupTrace.Log("MainViewModel 服務建立完成");
            ThemeManager.Apply(Settings.Theme);
            Helpers.StartupTrace.Log("主題套用完成");

            _fileWatcher.FileCreated += OnFileCreated;
            _fileWatcher.FileDeleted += OnFileDeleted;
            _fileWatcher.FileRenamed += OnFileRenamed;
            Helpers.StartupTrace.Log("MainViewModel 建構完成");
        }

        private void OnArchivePasswordCanceled(string archivePath)
        {
            if (!string.IsNullOrWhiteSpace(CurrentFolderPath) &&
                !string.Equals(CurrentFolderPath, archivePath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _preloadCts?.Cancel();
            _thumbnailCts?.Cancel();

            try
            {
                Application.Current?.Dispatcher?.InvokeAsync(() =>
                {
                    StatusMessage = "已取消輸入密碼";
                    IsImageLoading = false;
                    IsBusyLoading = false;
                }, DispatcherPriority.Background);
            }
            catch
            {
              
            }
        }

        private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(AppSettings.ArchiveLoadStrategy))
            {
                _imageService.ArchiveLoadStrategy = Settings.ArchiveLoadStrategy;
            }
            else if (e.PropertyName == nameof(AppSettings.Theme))
            {
                ThemeManager.Apply(Settings.Theme);
            }
            else if (e.PropertyName is nameof(AppSettings.WaterfallLayout)
                     or nameof(AppSettings.WaterfallItemSize)
                     or nameof(AppSettings.WaterfallShowFileName)
                     or nameof(AppSettings.SidebarThumbnailMode)
                     or nameof(AppSettings.SidebarWidth)
                     or nameof(AppSettings.MangaZoom)
                     or nameof(AppSettings.MangaAutoScrollSpeed))
            {
                _settingsSaveTimer.Stop();
                _settingsSaveTimer.Start();
            }
        }

        private static bool IsFolderPath(string path)
        {
            return !string.IsNullOrWhiteSpace(path) && Directory.Exists(path);
        }

        private ImageFilterOptions GetFilterOptions()
        {
            return ImageFilterOptions.FromSettings(Settings);
        }

        [ObservableProperty]
        private AppSettings _settings = new();
        [ObservableProperty]
        private ObservableCollection<ImageInfo> _images = new();
        [ObservableProperty]
        private ImageInfo? _currentImage;
        [ObservableProperty]
        private ImageInfo? _secondImage;
        [ObservableProperty]
        private BitmapSource? _displayImage;
        [ObservableProperty]
        private BitmapSource? _secondDisplayImage;
        [ObservableProperty]
        private int _currentIndex = -1;
        [ObservableProperty]
        private string _currentFolderPath = string.Empty;
        [ObservableProperty]
        private ViewMode _currentViewMode = ViewMode.Single;
        [ObservableProperty]
        private double _zoomLevel = 1.0;
        [ObservableProperty]
        private double _mangaZoomLevel = 1.0;
        [ObservableProperty]
        private double _waterfallZoomLevel = 1.0;
        [ObservableProperty]
        private double _panX;
        [ObservableProperty]
        private double _panY;
        [ObservableProperty]
        private bool _isFullScreen;
        [ObservableProperty]
        private bool _isSlideShowActive;

        [ObservableProperty]
        private bool _isMangaAutoScrollActive;

        [ObservableProperty]
        private bool _isBusyLoading;

        [ObservableProperty]
        private bool _isImageLoading;
        [ObservableProperty]
        private bool _isSharing;
        [ObservableProperty]
        private string _statusMessage = "就緒";
        [ObservableProperty]
        private bool _fitToWindow = true;
        [ObservableProperty]
        private double _scrollOffset;
        [ObservableProperty]
        private bool _showEmptyState = true;
        [ObservableProperty]
        private bool _showWaterfallView = false;
        [ObservableProperty]
        private bool _isInfoPanelVisible;

        [ObservableProperty]
        private bool _isRenamingFileName;

        [ObservableProperty]
        private string _renameFileNameText = string.Empty;

        [ObservableProperty]
        private bool _isMangaOverviewVisible;

        [ObservableProperty]
        private byte[]? _currentGifData;

        [ObservableProperty]
        private bool _isCurrentAnimatedGif;

        public string PositionText => Images.Count > 0 && CurrentIndex >= 0
            ? $"第 {CurrentIndex + 1}/{Images.Count} 張"
            : LanguageManager.GetString("Status_NoImages");

        private void OnLanguageChanged(object? sender, EventArgs e)
        {
            OnPropertyChanged(nameof(PositionText));
        }
        public string PositionShortText => Images.Count > 0 && CurrentIndex >= 0
            ? $"{CurrentIndex + 1} / {Images.Count}"
            : string.Empty;
        public string CurrentFolderName
        {
            get
            {
                var path = CurrentFolderPath;
                if (string.IsNullOrWhiteSpace(path))
                {
                    return string.Empty;
                }

                var trimmed = path.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
                var name = System.IO.Path.GetFileName(trimmed);
                return string.IsNullOrEmpty(name) ? trimmed : name;
            }
        }
        public bool HasImages => Images.Count > 0;
        public IReadOnlyList<ImageInfo> SelectedImages => Images.Where(i => i.IsSelected).ToList();

        public event EventHandler<IReadOnlyList<ImageInfo>>? BatchPrintRequested;
        public event EventHandler<IReadOnlyList<ImageInfo>>? BatchRenameRequested;
        public event EventHandler<BatchZipRequest>? BatchZipRequested;

        public sealed class BatchZipRequest
        {
            public BatchZipRequest(IReadOnlyList<ImageInfo> images, int skippedCount)
            {
                Images = images;
                SkippedCount = skippedCount;
            }

            public IReadOnlyList<ImageInfo> Images { get; }
            public int SkippedCount { get; }
        }
        public bool IsCurrentFolderBookmarked => IsFolderBookmarked(GetCurrentFolderBookmarkPath());
        public bool IsCurrentFolderBookmarkAvailable => !string.IsNullOrWhiteSpace(GetCurrentFolderBookmarkPath());

        public bool IsDoublePage => CurrentViewMode == ViewMode.DoublePage;

        public bool IsMangaMode => CurrentViewMode == ViewMode.Manga;

        public bool IsSingleMode => CurrentViewMode == ViewMode.Single;

        public double ActiveZoomLevel => IsMangaMode ? MangaZoomLevel : ZoomLevel;

        partial void OnZoomLevelChanged(double value)
        {
            OnPropertyChanged(nameof(ActiveZoomLevel));
        }

        partial void OnMangaZoomLevelChanged(double value)
        {
            OnPropertyChanged(nameof(ActiveZoomLevel));
            Settings.MangaZoom = Math.Round(value, 3);
        }
        partial void OnCurrentViewModeChanged(ViewMode value)
        {
            OnPropertyChanged(nameof(ActiveZoomLevel));
            if (value != ViewMode.Manga)
            {
                StopMangaAutoScroll();
                IsMangaOverviewVisible = false;
                ReleaseMangaPages();
            }
        }

        partial void OnShowWaterfallViewChanged(bool value)
        {
            if (value)
            {
                StopMangaAutoScroll();
                ReturnToWaterfallOnEscape = false;
            }
        }

        public bool ReturnToWaterfallOnEscape { get; private set; }

        public void UpdatePdfRenderTargetWidth(int? targetWidth)
        {
            var bucketedWidth = BucketPdfRenderWidth(targetWidth);
            if (_pdfRenderTargetWidth == bucketedWidth)
            {
                return;
            }

            _pdfRenderTargetWidth = bucketedWidth;
            if (CurrentImage?.SourceKind == ImageSourceKind.PdfPage &&
                !IsMangaMode &&
                !ShowWaterfallView)
            {
                _ = LoadCurrentImage();
            }
        }

        private static int? BucketPdfRenderWidth(int? targetWidth)
        {
            if (!targetWidth.HasValue || targetWidth.Value <= 0)
            {
                return null;
            }

            var width = targetWidth.Value;
            if (width <= 1200) return 1200;
            if (width <= 1800) return 1800;
            if (width <= 2400) return 2400;
            return 3200;
        }

        private readonly (int Width, int Height) _displayDecodeBox = Helpers.DisplayInfo.GetLargestScreenPixelSize();

        private bool UsesFitDecode(ImageInfo image)
        {
            return !IsMangaMode && image.SourceKind != ImageSourceKind.PdfPage;
        }

        private Task<BitmapSource?> LoadDisplayImageAsync(
            ImageInfo image,
            CancellationToken token,
            PdfRenderPriority priority)
        {
            return UsesFitDecode(image)
                ? _imageService.LoadImageFitAsync(image, _displayDecodeBox.Width, _displayDecodeBox.Height, token)
                : _imageService.LoadImageAsync(image, GetImageDecodeWidth(image), token, priority);
        }

        public bool IsResolutionUpgradeInProgress { get; private set; }

        public async Task EnsureFullResolutionAsync()
        {
            var image = CurrentImage;
            var display = DisplayImage;
            var secondImage = SecondImage;
            var secondDisplay = SecondDisplayImage;
            var needMain = image != null && ImageService.IsReducedDecode(display);
            var needSecond = secondImage != null && ImageService.IsReducedDecode(secondDisplay);
            if (!needMain && !needSecond)
            {
                return;
            }

            var token = _preloadCts?.Token ?? CancellationToken.None;
            var mainTask = needMain ? _imageService.LoadImageAsync(image!, null, token) : null;
            var secondTask = needSecond ? _imageService.LoadImageAsync(secondImage!, null, token) : null;
            var full = mainTask != null ? await mainTask : null;
            var fullSecond = secondTask != null ? await secondTask : null;
            if (token.IsCancellationRequested)
            {
                return;
            }

            IsResolutionUpgradeInProgress = true;
            try
            {
                if (full != null && ReferenceEquals(CurrentImage, image) && ReferenceEquals(DisplayImage, display))
                {
                    DisplayImage = full;
                }

                if (fullSecond != null && ReferenceEquals(SecondImage, secondImage) &&
                    ReferenceEquals(SecondDisplayImage, secondDisplay))
                {
                    SecondDisplayImage = fullSecond;
                }
            }
            finally
            {
                IsResolutionUpgradeInProgress = false;
            }
        }

        public async Task<BitmapSource?> GetFullResolutionDisplayImageAsync()
        {
            var display = DisplayImage;
            var image = CurrentImage;
            if (display == null || image == null || !ImageService.IsReducedDecode(display))
            {
                return display;
            }

            return await _imageService.LoadImageAsync(image, null) ?? display;
        }

        private int? GetImageDecodeWidth(ImageInfo image)
        {
            if (IsMangaMode)
            {
                return _mangaDecodeWidth;
            }

            return image.SourceKind == ImageSourceKind.PdfPage
                ? _pdfRenderTargetWidth
                : null;
        }

        partial void OnCurrentFolderPathChanged(string value)
        {
            OnPropertyChanged(nameof(CurrentFolderName));
            OnPropertyChanged(nameof(IsCurrentFolderBookmarked));
            OnPropertyChanged(nameof(IsCurrentFolderBookmarkAvailable));
        }
        partial void OnCurrentIndexChanged(int value)
        {
            if (_suppressIndexChangeHandling)
                return;
            if (value < 0 || value >= Images.Count)
                return;

            SyncSlideshowShufflePositionToIndex(value);

            _ = LoadCurrentImage();
            if (IsCurrentPdfDocument())
            {
                PrioritizeThumbnailLoading(GetCurrentThumbnailWindow());
            }
        }

        partial void OnCurrentImageChanged(ImageInfo? value)
        {
            if (IsRenamingFileName)
            {
                IsRenamingFileName = false;
            }
        }

        partial void OnIsFullScreenChanged(bool value)
        {
            if (!value)
            {
                StopSlideShow();
            }
        }

        [RelayCommand]
        private async Task OpenFile()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = ImageService.OpenFileDialogFilter,
                Title = "開啟圖片/壓縮包"
            };

            if (dialog.ShowDialog() == true)
            {
                await LoadImageFromPath(dialog.FileName);
            }
        }
        [RelayCommand]
        private async Task OpenFolder()
        {
            var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "選擇圖片資料夾",
                ShowNewFolderButton = false
            };

            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                await LoadFolder(dialog.SelectedPath);
            }
        }

        [RelayCommand]
        private void GoToFirst()
        {
            if (HasImages)
            {
                CurrentIndex = 0;
            }
        }

        [RelayCommand]
        private void GoToLast()
        {
            if (HasImages)
            {
                CurrentIndex = Images.Count - 1;
            }
        }

        [RelayCommand]
        private void GoPrevious()
        {
            if (Images.Count == 0)
                return;

            if (CurrentIndex < 0)
            {
                CurrentIndex = 0;
                return;
            }

            var step = CurrentViewMode == ViewMode.DoublePage && !CurrentImage?.IsWide == true ? 2 : 1;
            var targetIndex = CurrentIndex - step;
            if (targetIndex < 0)
                targetIndex = Images.Count - 1;

            CurrentIndex = targetIndex;
        }

        [RelayCommand]
        private void GoNext()
        {
            if (Images.Count == 0)
                return;

            if (CurrentIndex < 0)
            {
                CurrentIndex = 0;
                return;
            }

            var step = CurrentViewMode == ViewMode.DoublePage && !CurrentImage?.IsWide == true ? 2 : 1;
            var targetIndex = CurrentIndex + step;
            if (targetIndex >= Images.Count)
                targetIndex = 0;

            CurrentIndex = targetIndex;
        }

        [RelayCommand]
        private void GoToIndex(int index)
        {
            if (index >= 0 && index < Images.Count)
            {
                CurrentIndex = index;
            }
        }

        [RelayCommand]
        private void ZoomIn()
        {
            if (IsMangaMode)
            {
                MangaZoomLevel = Math.Min(5.0, MangaZoomLevel * 1.25);
            }
            else
            {
                ZoomLevel = Math.Min(5.0, ZoomLevel * 1.25);
                FitToWindow = false;
            }
        }
        [RelayCommand]
        private void ZoomOut()
        {
            if (IsMangaMode)
            {
                MangaZoomLevel = Math.Max(0.1, MangaZoomLevel / 1.25);
            }
            else
            {
                ZoomLevel = Math.Max(0.1, ZoomLevel / 1.25);
                FitToWindow = false;
            }
        }

        [RelayCommand]
        private void ZoomToFit()
        {
            if (IsMangaMode)
            {
                MangaZoomLevel = 1.0;
            }
            else
            {
                ZoomLevel = 1.0;
                FitToWindow = true;
            }
            PanX = 0;
            PanY = 0;
        }

        [RelayCommand]
        private void ZoomToActual()
        {
            if (IsMangaMode)
            {
                MangaZoomLevel = 1.0;
            }
            else
            {
                ZoomLevel = 1.0;
                FitToWindow = false;
            }
        }
        [RelayCommand]
        private void ToggleFullScreen()
        {
            IsFullScreen = !IsFullScreen;
        }

        [RelayCommand]
        private void ToggleFitToActual()
        {
            if (FitToWindow)
            {
                ZoomToActual();
            }
            else
            {
                ZoomToFit();
            }
        }

        [RelayCommand]
        private void ToggleViewMode()
        {
            CurrentViewMode = CurrentViewMode switch
            {
                ViewMode.Single => ViewMode.Manga,
                ViewMode.Manga => ViewMode.DoublePage,
                ViewMode.DoublePage => ViewMode.Single,
                _ => ViewMode.Single
            };

            if (ShowWaterfallView)
            {
                ShowWaterfallView = false;
            }

            OnPropertyChanged(nameof(IsDoublePage));
            OnPropertyChanged(nameof(IsMangaMode));
            OnPropertyChanged(nameof(IsSingleMode));
            if (CurrentViewMode == ViewMode.Manga)
            {

                _ = LoadMangaModeImages();
            }
            _ = LoadCurrentImage();

            StatusMessage = $"已切換至 {CurrentViewMode switch
            {
                ViewMode.Single => "單圖模式",
                ViewMode.Manga => "漫畫模式",
                ViewMode.DoublePage => "雙頁模式",
                _ => "未知模式"
            }}";
        }

        [RelayCommand]
        private async Task ToggleFilter()
        {
            if (!IsFolderPath(CurrentFolderPath))
            {
                StatusMessage = "過濾僅對普通資料夾生效";
                return;
            }

            var previousCount = Images.Count;
            Settings.FiltersEnabled = !Settings.FiltersEnabled;
            Settings.Save();

            await LoadFolder(CurrentFolderPath);

            if (Settings.FiltersEnabled)
            {
                var hiddenCount = Math.Max(0, previousCount - Images.Count);
                StatusMessage = $"過濾已啟用：隱藏 {hiddenCount} 張";
            }
            else
            {
                StatusMessage = "過濾已關閉";
            }
        }

        [RelayCommand]
        private void ToggleSharpen()
        {
            if (!Effects.SharpenEffect.IsAvailable)
            {
                StatusMessage = "銳化無法使用：顯示卡不支援銳化著色器";
                return;
            }

            Settings.SharpenEnabled = !Settings.SharpenEnabled;
            RequestSettingsSave();

            if (!Settings.SharpenEnabled)
            {
                StatusMessage = "銳化已關閉";
                return;
            }

            var scope = Settings.SharpenScope == SharpenScope.Always ? "一律" : "僅放大時";
            var message = $"銳化已開啟（強度 {Math.Round(Settings.SharpenStrength * 100)}%，{scope}）";
            if (IsMangaMode || ShowWaterfallView)
            {
                message += "；漫畫、瀑布流暫不套用";
            }
            StatusMessage = message;
        }

        [RelayCommand]
        private void SetViewMode(ViewMode mode)
        {
            if (ShowWaterfallView)
            {
                ShowWaterfallView = false;
            }

            CurrentViewMode = mode;
            OnPropertyChanged(nameof(IsDoublePage));
            OnPropertyChanged(nameof(IsMangaMode));
            OnPropertyChanged(nameof(IsSingleMode));

            if (CurrentViewMode == ViewMode.Manga)
            {
                RequestMangaViewportImages(CurrentIndex);
            }

            _ = LoadCurrentImage();
        }
        [RelayCommand]
        private void ToggleSlideShow()
        {
            if (IsSlideShowActive)
            {
                StopSlideShow();
            }
            else
            {
                StartSlideShow();
            }
        }

        [RelayCommand]
        private void ToggleMangaAutoScroll()
        {
            if (IsMangaAutoScrollActive)
            {
                StopMangaAutoScroll("漫畫自動滾動已暫停");
                return;
            }

            if (!HasImages || !IsMangaMode || ShowWaterfallView)
            {
                StatusMessage = "漫畫自動滾動僅在漫畫模式可用";
                return;
            }

            if (IsSlideShowActive)
            {
                StopSlideShow();
            }

            IsMangaAutoScrollActive = true;
            StatusMessage = "漫畫自動滾動中...";
        }

        public void StopMangaAutoScroll(string? statusMessage = null)
        {
            if (!IsMangaAutoScrollActive)
            {
                return;
            }

            IsMangaAutoScrollActive = false;
            if (!string.IsNullOrWhiteSpace(statusMessage))
            {
                StatusMessage = statusMessage;
            }
        }

        [RelayCommand]
        private async Task RotateImage(double angle)
        {
            var image = CurrentImage;
            var source = await GetFullResolutionDisplayImageAsync();
            if (source != null && ReferenceEquals(CurrentImage, image))
            {
                DisplayImage = _imageService.RotateImage(source, angle);
            }
        }
        [RelayCommand]
        private async Task Rotate90()
        {
            if (ShowWaterfallView)
            {
                var selectedImages = Images.Where(img => img.IsSelected).ToList();
                if (selectedImages.Count > 0)
                {
                    RotateSelectedThumbnails(selectedImages);
                    return;
                }
            }

            await RotateImage(90.0);
        }

        private void RotateSelectedThumbnails(List<ImageInfo> selectedImages)
        {
            foreach (var img in selectedImages)
            {
                img.RotationAngle = (img.RotationAngle + 90) % 360;

                if (img.Thumbnail != null)
                {
                    img.Thumbnail = _imageService.RotateImage(img.Thumbnail, 90.0);
                }
            }
        }

        private async Task RotateSelectedImages(List<ImageInfo> selectedImages)
        {
            foreach (var img in selectedImages)
            {
                try
                {
                    var bitmap = _imageService.LoadImage(img.FilePath);
                    if (bitmap != null)
                    {
                        var rotated = _imageService.RotateImage(bitmap, 90.0);

                        await Task.Run(() => _imageService.SaveRotatedImage(img.FilePath, rotated));

                        await Application.Current.Dispatcher.InvokeAsync(() =>
                        {
                            img.Thumbnail = _imageService.LoadThumbnail(img.FilePath, Settings.ThumbnailSize);
                        });
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"旋轉圖片失敗 {img.FileName}: {ex.Message}");
                }
            }
        }
        [RelayCommand]
        private async Task CopyToClipboard()
        {
            var image = await GetFullResolutionDisplayImageAsync();
            if (image != null)
            {
                Clipboard.SetImage(image);
                StatusMessage = "已複製到剪貼簿";
            }
        }

        [RelayCommand]
        private async Task ShareCurrentImage()
        {
            if (IsSharing)
                return;

            var selected = Images.Where(i => i.IsSelected && !string.IsNullOrWhiteSpace(i.FilePath) && File.Exists(i.FilePath))
                              .Select(i => i.FilePath)
                              .ToList();
            if (selected.Count > 0)
            {
                await ShareFilesAsync(selected);
                return;
            }
            if (CurrentImage == null || string.IsNullOrWhiteSpace(CurrentImage.FilePath) || !File.Exists(CurrentImage.FilePath))
            {
                StatusMessage = "沒有可分享的圖片";
                return;
            }

            await ShareFilesAsync(new[] { CurrentImage.FilePath });
        }

        [RelayCommand]
        private async Task ShareAllImages()
        {
            if (IsSharing)
                return;

            if (!HasImages)
            {
                StatusMessage = "沒有可分享的圖片";
                return;
            }

            var files = Images.Select(i => i.FilePath).Where(File.Exists).ToList();
            if (files.Count == 0)
            {
                StatusMessage = "沒有可分享的圖片";
                return;
            }

            await ShareFilesAsync(files);
        }

        [RelayCommand]
        private void BatchPrint()
        {
            var selected = SelectedImages;
            if (selected.Count == 0)
            {
                StatusMessage = "請先選擇要列印的圖片";
                return;
            }

            BatchPrintRequested?.Invoke(this, selected);
        }

        private async Task ShareFilesAsync(IEnumerable<string> filePaths)
        {
            try
            {
                IsSharing = true;
                StatusMessage = "正在通過 LocalSend 分享...";

                var result = await _localSendService.SendAsync(filePaths);

                if (result.Success)
                {
                    if (result.SkippedMissing > 0)
                    {
                        StatusMessage = $"已呼叫 LocalSend 處理 {result.SentCount} 張，跳過 {result.SkippedMissing} 張缺失檔案";
                    }
                    else
                    {
                        StatusMessage = $"已呼叫 LocalSend 處理 {result.SentCount} 張圖片，如未自動傳送請在 LocalSend 中確認";
                    }
                }
                else
                {
                    StatusMessage = $"分享失敗: {result.ErrorMessage}";
                }
            }
            catch (Exception ex)
            {
                StatusMessage = $"分享失敗: {ex.Message}";
            }
            finally
            {
                IsSharing = false;
            }
        }

        [RelayCommand]
        private void OpenInExplorer()
        {
            if (CurrentImage != null && File.Exists(CurrentImage.FilePath))
            {
                Process.Start("explorer.exe", $"/select,\"{CurrentImage.FilePath}\"");
            }
        }

        [RelayCommand]
        private void OpenMap()
        {
            if (CurrentImage?.ExifGpsLatitude is not double latitude ||
                CurrentImage.ExifGpsLongitude is not double longitude)
            {
                return;
            }

            try
            {
                var name = Uri.EscapeDataString(CurrentImage.FileName ?? "Photo");
                string url;
                switch (Settings.MapProvider)
                {
                    case MapProvider.Google:
                        url = BuildGoogleUrl(latitude, longitude);
                        break;
                    default:
                        var converted = ToGcj02(latitude, longitude);
                        url = BuildAmapUrl(converted.Latitude, converted.Longitude, name);
                        break;
                }
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                StatusMessage = $"開啟地圖失敗: {ex.Message}";
            }
        }

        private static string BuildAmapUrl(double latitude, double longitude, string name)
        {
            var latText = latitude.ToString("F6", CultureInfo.InvariantCulture);
            var lonText = longitude.ToString("F6", CultureInfo.InvariantCulture);
            return $"https://uri.amap.com/marker?position={lonText},{latText}&name={name}";
        }

        private static string BuildGoogleUrl(double latitude, double longitude)
        {
            var latText = latitude.ToString("F6", CultureInfo.InvariantCulture);
            var lonText = longitude.ToString("F6", CultureInfo.InvariantCulture);
            return $"https://www.google.com/maps/search/?api=1&query={latText},{lonText}";
        }

        private static (double Latitude, double Longitude) ToGcj02(double latitude, double longitude)
        {
            if (IsOutOfChina(latitude, longitude))
            {
                return (latitude, longitude);
            }

            var dLat = TransformLat(longitude - 105.0, latitude - 35.0);
            var dLon = TransformLon(longitude - 105.0, latitude - 35.0);
            var radLat = latitude / 180.0 * Math.PI;
            var magic = Math.Sin(radLat);
            magic = 1 - GcjEe * magic * magic;
            var sqrtMagic = Math.Sqrt(magic);
            dLat = (dLat * 180.0) / ((GcjA * (1 - GcjEe)) / (magic * sqrtMagic) * Math.PI);
            dLon = (dLon * 180.0) / (GcjA / sqrtMagic * Math.Cos(radLat) * Math.PI);
            var mgLat = latitude + dLat;
            var mgLon = longitude + dLon;
            return (mgLat, mgLon);
        }

        private static bool IsOutOfChina(double latitude, double longitude)
        {
            return longitude < 72.004 || longitude > 137.8347 ||
                   latitude < 0.8293 || latitude > 55.8271;
        }

        private static double TransformLat(double x, double y)
        {
            var ret = -100.0 + 2.0 * x + 3.0 * y + 0.2 * y * y + 0.1 * x * y + 0.2 * Math.Sqrt(Math.Abs(x));
            ret += (20.0 * Math.Sin(6.0 * x * Math.PI) + 20.0 * Math.Sin(2.0 * x * Math.PI)) * 2.0 / 3.0;
            ret += (20.0 * Math.Sin(y * Math.PI) + 40.0 * Math.Sin(y / 3.0 * Math.PI)) * 2.0 / 3.0;
            ret += (160.0 * Math.Sin(y / 12.0 * Math.PI) + 320.0 * Math.Sin(y * Math.PI / 30.0)) * 2.0 / 3.0;
            return ret;
        }

        private static double TransformLon(double x, double y)
        {
            var ret = 300.0 + x + 2.0 * y + 0.1 * x * x + 0.1 * x * y + 0.1 * Math.Sqrt(Math.Abs(x));
            ret += (20.0 * Math.Sin(6.0 * x * Math.PI) + 20.0 * Math.Sin(2.0 * x * Math.PI)) * 2.0 / 3.0;
            ret += (20.0 * Math.Sin(x * Math.PI) + 40.0 * Math.Sin(x / 3.0 * Math.PI)) * 2.0 / 3.0;
            ret += (150.0 * Math.Sin(x / 12.0 * Math.PI) + 300.0 * Math.Sin(x / 30.0 * Math.PI)) * 2.0 / 3.0;
            return ret;
        }

        [RelayCommand]
        private void SetAsWallpaper()
        {
            StatusMessage = "設定桌布功能暫未實現";
        }

        [RelayCommand]
        private void ToggleBookmark()
        {
            if (ShowWaterfallView)
            {
                var selectedImages = Images.Where(img => img.IsSelected && !string.IsNullOrWhiteSpace(img.FilePath)).ToList();
                if (selectedImages.Count > 0)
                {
                    bool shouldBookmark = selectedImages.Any(img => !img.IsBookmarked);
                    var selectedPaths = new HashSet<string>(selectedImages.Select(i => i.FilePath), StringComparer.OrdinalIgnoreCase);

                    if (shouldBookmark)
                    {
                        var existing = new HashSet<string>(
                            Settings.Bookmarks
                                .Where(b => b.Type == BookmarkType.Image && !string.IsNullOrWhiteSpace(b.FilePath))
                                .Select(b => b.FilePath),
                            StringComparer.OrdinalIgnoreCase);

                        foreach (var img in selectedImages)
                        {
                            img.IsBookmarked = true;
                            if (existing.Add(img.FilePath))
                            {
                                Settings.Bookmarks.Add(new Bookmark
                                {
                                    FilePath = img.FilePath,
                                    Name = img.FileName,
                                    Type = BookmarkType.Image,
                                    SortKey = img.FileName
                                });
                            }
                        }

                        AutoAddFavoriteFoldersForImages(selectedImages);
                        StatusMessage = $"已收藏 {selectedImages.Count} 張";
                    }
                    else
                    {
                        foreach (var img in selectedImages)
                        {
                            img.IsBookmarked = false;
                        }

                        Settings.Bookmarks.RemoveAll(b => b.Type == BookmarkType.Image &&
                                                          !string.IsNullOrWhiteSpace(b.FilePath) &&
                                                          selectedPaths.Contains(b.FilePath));
                        StatusMessage = $"已取消收藏 {selectedImages.Count} 張";
                    }

                    Settings.Save();
                    RefreshBookmarkStates();
                    return;
                }
            }

            if (CurrentImage != null)
            {
                CurrentImage.IsBookmarked = !CurrentImage.IsBookmarked;

                var bookmarkKey = CurrentImage.CacheKey;
                if (CurrentImage.IsBookmarked)
                {
                    if (!Settings.Bookmarks.Any(b => b.Type == BookmarkType.Image && b.FilePath == bookmarkKey))
                    {
                        var displayName = CurrentImage.SourceKind == ImageSourceKind.PdfPage
                            ? $"{Path.GetFileName(CurrentImage.FilePath)} - {CurrentImage.FileName}"
                            : CurrentImage.FileName;

                        Settings.Bookmarks.Add(new Bookmark
                        {
                            FilePath = bookmarkKey,
                            Name = displayName,
                            Type = BookmarkType.Image,
                            SortKey = displayName,
                            PageIndex = CurrentImage.PdfPageIndex
                        });
                    }
                    AutoAddFavoriteFoldersForImages(new[] { CurrentImage });
                    StatusMessage = "已新增書籤";
                }
                else
                {
                    Settings.Bookmarks.RemoveAll(b => b.Type == BookmarkType.Image && b.FilePath == bookmarkKey);
                    StatusMessage = "已移除書籤";
                }

                Settings.Save();
                RefreshBookmarkStates();
            }
        }

        private void AutoAddFavoriteFoldersForImages(IEnumerable<ImageInfo> images)
        {
            if (images == null)
            {
                return;
            }

            var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var image in images)
            {
                var folderPath = GetImageParentFolderPath(image);
                if (string.IsNullOrWhiteSpace(folderPath) || !added.Add(folderPath))
                {
                    continue;
                }

                AddFavoriteFolderIfMissing(folderPath);
            }
        }

        private static string? GetImageParentFolderPath(ImageInfo? image)
        {
            if (image == null)
            {
                return null;
            }

            string? path = null;
            switch (image.SourceKind)
            {
                case ImageSourceKind.File:
                    path = Path.GetDirectoryName(image.FilePath);
                    break;
                case ImageSourceKind.ZipEntry:
                    path = image.ArchivePath;
                    break;
                case ImageSourceKind.PdfPage:
                    path = image.FilePath;
                    break;
            }

            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }

            try
            {
                var normalized = Path.GetFullPath(path);
                return Directory.Exists(normalized) || File.Exists(normalized) ? normalized : null;
            }
            catch
            {
                return null;
            }
        }

        private bool AddFavoriteFolderIfMissing(string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath))
            {
                return false;
            }

            string normalized;
            try
            {
                normalized = Path.GetFullPath(folderPath);
            }
            catch
            {
                return false;
            }

            if (!Directory.Exists(normalized) && !File.Exists(normalized))
            {
                return false;
            }

            if (Settings.Bookmarks.Any(b => b.Type == BookmarkType.Folder &&
                                            string.Equals(b.FilePath, normalized, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            var displayName = Path.GetFileName(normalized);
            if (string.IsNullOrWhiteSpace(displayName))
            {
                displayName = normalized;
            }

            Settings.Bookmarks.Add(new Bookmark
            {
                FilePath = normalized,
                Name = displayName,
                Type = BookmarkType.Folder,
                SortKey = displayName,
                CreatedAt = DateTime.Now,
                IsExpanded = true
            });

            var currentPath = GetCurrentFolderBookmarkPath();
            if (!string.IsNullOrWhiteSpace(currentPath) &&
                string.Equals(currentPath, normalized, StringComparison.OrdinalIgnoreCase))
            {
                OnPropertyChanged(nameof(IsCurrentFolderBookmarked));
            }

            return true;
        }

        [RelayCommand]
        private void ToggleCurrentFolderBookmark()
        {
            var folderPath = GetCurrentFolderBookmarkPath();
            if (string.IsNullOrWhiteSpace(folderPath))
            {
                StatusMessage = "當前沒有可收藏的路徑";
                return;
            }

            if (IsFolderBookmarked(folderPath))
            {
                RemoveFavoriteImagesUnderFolder(folderPath);
                Settings.Bookmarks.RemoveAll(b => b.Type == BookmarkType.Folder &&
                                                  string.Equals(b.FilePath, folderPath, StringComparison.OrdinalIgnoreCase));
                Settings.Save();
                RefreshBookmarkStates();
                StatusMessage = "已取消收藏當前路徑";
                return;
            }

            if (AddFavoriteFolderIfMissing(folderPath))
            {
                Settings.Save();
                RefreshBookmarkStates();
                StatusMessage = "已收藏當前路徑";
            }
        }

        public void RefreshBookmarkStates()
        {
            var bookmarked = new HashSet<string>(
                Settings.Bookmarks
                    .Where(b => b.Type == BookmarkType.Image && !string.IsNullOrWhiteSpace(b.FilePath))
                    .Select(b => b.FilePath),
                StringComparer.OrdinalIgnoreCase);

            foreach (var img in Images)
            {
                var isBookmarked = bookmarked.Contains(img.CacheKey);
                if (img.IsBookmarked != isBookmarked)
                {
                    img.IsBookmarked = isBookmarked;
                }
            }

            if (CurrentImage != null)
            {
                CurrentImage.IsBookmarked = bookmarked.Contains(CurrentImage.CacheKey);
            }

            OnPropertyChanged(nameof(IsCurrentFolderBookmarked));
            OnPropertyChanged(nameof(IsCurrentFolderBookmarkAvailable));
        }

        private string? GetCurrentFolderBookmarkPath()
        {
            var path = CurrentFolderPath;
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }

            try
            {
                var normalized = Path.GetFullPath(path);
                return Directory.Exists(normalized) || File.Exists(normalized) ? normalized : null;
            }
            catch
            {
                return null;
            }
        }

        private bool IsFolderBookmarked(string? folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath))
            {
                return false;
            }

            return Settings.Bookmarks.Any(b => b.Type == BookmarkType.Folder &&
                                               string.Equals(b.FilePath, folderPath, StringComparison.OrdinalIgnoreCase));
        }

        private void RemoveFavoriteImagesUnderFolder(string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath))
            {
                return;
            }

            string normalized;
            try
            {
                normalized = Path.GetFullPath(folderPath);
            }
            catch
            {
                return;
            }

            Settings.Bookmarks.RemoveAll(b => b.Type == BookmarkType.Image &&
                                              IsBookmarkUnderFolder(b.FilePath, normalized));
        }

        private static bool IsBookmarkUnderFolder(string? bookmarkKey, string folderPath)
        {
            if (string.IsNullOrWhiteSpace(bookmarkKey) || string.IsNullOrWhiteSpace(folderPath))
            {
                return false;
            }

            var resolvedPath = ResolveBookmarkPath(bookmarkKey);
            if (string.IsNullOrWhiteSpace(resolvedPath))
            {
                return false;
            }

            return IsPathUnderFolder(resolvedPath, folderPath);
        }

        private static string? ResolveBookmarkPath(string bookmarkKey)
        {
            if (bookmarkKey.StartsWith("pdf:", StringComparison.OrdinalIgnoreCase))
            {
                var payload = bookmarkKey.Substring(4);
                var separatorIndex = payload.IndexOf("|page=", StringComparison.OrdinalIgnoreCase);
                return separatorIndex >= 0 ? payload.Substring(0, separatorIndex) : payload;
            }

            if (bookmarkKey.StartsWith("zip:", StringComparison.OrdinalIgnoreCase))
            {
                var payload = bookmarkKey.Substring(4);
                var separatorIndex = payload.IndexOf('|');
                return separatorIndex >= 0 ? payload.Substring(0, separatorIndex) : payload;
            }

            return bookmarkKey;
        }

        private static bool IsPathUnderFolder(string itemPath, string folderPath)
        {
            if (string.IsNullOrWhiteSpace(itemPath) || string.IsNullOrWhiteSpace(folderPath))
            {
                return false;
            }

            try
            {
                var itemFullPath = Path.GetFullPath(itemPath);
                var folderFullPath = Path.GetFullPath(folderPath);
                if (string.Equals(itemFullPath, folderFullPath, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (!folderFullPath.EndsWith(Path.DirectorySeparatorChar))
                {
                    folderFullPath += Path.DirectorySeparatorChar;
                }

                return itemFullPath.StartsWith(folderFullPath, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        [RelayCommand]
        private void ToggleSidebar()
        {
            Settings.ShowSidebar = !Settings.ShowSidebar;
            if (Settings.ShowSidebar)
            {
                ShowWaterfallView = false;
            }
        }

        [RelayCommand]
        private void ToggleWaterfallView()
        {
            ShowWaterfallView = !ShowWaterfallView;
            if (ShowWaterfallView)
            {
                Settings.ShowSidebar = false;
            }
        }

        [RelayCommand]
        private void ToggleInfoPanel()
        {
            IsInfoPanelVisible = !IsInfoPanelVisible;
        }

        [RelayCommand]
        private void BatchRename()
        {
            var selected = SelectedImages;
            if (selected.Count == 0)
            {
                StatusMessage = "沒有可重新命名的圖片";
                return;
            }

            var renamable = selected.Where(IsRenamableImage).ToList();
            if (renamable.Count == 0)
            {
                StatusMessage = "壓縮包內圖片、PDF 頁面不可重新命名";
                return;
            }

            var skipped = selected.Count - renamable.Count;
            if (skipped > 0)
            {
                StatusMessage = $"已跳過 {skipped} 張不可重新命名的圖片";
            }

            BatchRenameRequested?.Invoke(this, renamable);
        }

        [RelayCommand]
        private void BatchZip()
        {
            var selected = SelectedImages;
            if (selected.Count == 0)
            {
                StatusMessage = "沒有可壓縮的圖片";
                return;
            }

            var eligible = selected.Where(IsZipEligibleImage).ToList();
            if (eligible.Count == 0)
            {
                StatusMessage = "沒有可壓縮的圖片";
                return;
            }

            var skipped = selected.Count - eligible.Count;
            BatchZipRequested?.Invoke(this, new BatchZipRequest(eligible, skipped));
        }

        [RelayCommand]
        private void BeginRenameFileName()
        {
            TryStartRenameFileName(ensureInfoPanelVisible: false);
        }

        [RelayCommand]
        private void OpenInfoPanelAndRenameFileName()
        {
            TryStartRenameFileName(ensureInfoPanelVisible: true);
        }

        private void TryStartRenameFileName(bool ensureInfoPanelVisible)
        {
            if (ensureInfoPanelVisible && CurrentImage != null)
            {
                IsInfoPanelVisible = true;
            }

            if (!TryGetRenamableCurrentImage(out var image, out var message))
            {
                if (!string.IsNullOrWhiteSpace(message))
                {
                    StatusMessage = message;
                }
                return;
            }

            RenameFileNameText = Path.GetFileNameWithoutExtension(image.FilePath);
            IsRenamingFileName = true;
        }

        [RelayCommand]
        private void ConfirmRenameFileName()
        {
            if (!IsRenamingFileName)
            {
                return;
            }

            if (!TryGetRenamableCurrentImage(out var image, out var message))
            {
                if (!string.IsNullOrWhiteSpace(message))
                {
                    StatusMessage = message;
                }
                IsRenamingFileName = false;
                return;
            }

            var oldPath = image.FilePath;
            var directory = Path.GetDirectoryName(oldPath);
            if (string.IsNullOrWhiteSpace(directory))
            {
                StatusMessage = "檔案路徑無效";
                return;
            }

            var extension = Path.GetExtension(oldPath);
            var baseName = NormalizeRenameFileName(RenameFileNameText, extension);
            if (string.IsNullOrWhiteSpace(baseName))
            {
                StatusMessage = "檔名不能為空";
                return;
            }

            if (ContainsInvalidFileNameChars(baseName))
            {
                StatusMessage = "檔名包含非法字元";
                return;
            }

            if (string.Equals(baseName, ".", StringComparison.Ordinal) ||
                string.Equals(baseName, "..", StringComparison.Ordinal))
            {
                StatusMessage = "檔名無效";
                return;
            }

            if (baseName.EndsWith(".", StringComparison.Ordinal))
            {
                StatusMessage = "檔名不能以點結尾";
                return;
            }

            var newPath = Path.Combine(directory, baseName + extension);
            if (string.Equals(newPath, oldPath, StringComparison.OrdinalIgnoreCase))
            {
                IsRenamingFileName = false;
                return;
            }

            if (File.Exists(newPath))
            {
                StatusMessage = "已存在同名檔案";
                return;
            }

            try
            {
                File.Move(oldPath, newPath);
            }
            catch (Exception ex)
            {
                StatusMessage = $"重新命名失敗: {ex.Message}";
                return;
            }

            if (ApplyFileRename(image, oldPath, newPath))
            {
                StatusMessage = $"已重新命名: {image.FileName}";
            }
            else
            {
                StatusMessage = $"檔案已重新命名並被過濾: {Path.GetFileName(newPath)}";
            }

            IsRenamingFileName = false;
        }

        [RelayCommand]
        private void CancelRenameFileName()
        {
            IsRenamingFileName = false;
        }

        public void ApplyBatchRename(IReadOnlyList<ImageInfo> images, string prefix, int startNumber, int numberPadding)
        {
            if (images == null || images.Count == 0)
            {
                StatusMessage = "沒有可重新命名的圖片";
                return;
            }

            var targets = images.Where(IsRenamableImage).ToList();
            if (targets.Count == 0)
            {
                StatusMessage = "沒有可重新命名的圖片";
                return;
            }

            if (startNumber < 0)
            {
                StatusMessage = "起始序號無效";
                return;
            }

            if (numberPadding < 0 || numberPadding > 8)
            {
                StatusMessage = "序號位數無效";
                return;
            }

            var safePrefix = prefix ?? string.Empty;
            if (ContainsInvalidFileNameChars(safePrefix))
            {
                StatusMessage = "字首包含非法字元";
                return;
            }

            var renameItems = new List<RenameItem>(targets.Count);
            for (int i = 0; i < targets.Count; i++)
            {
                var image = targets[i];
                var directory = Path.GetDirectoryName(image.FilePath);
                if (string.IsNullOrWhiteSpace(directory))
                {
                    StatusMessage = "檔案路徑無效";
                    return;
                }

                var extension = Path.GetExtension(image.FilePath);
                var sequenceText = FormatSequenceNumber(startNumber + i, numberPadding);
                var baseName = NormalizeRenameFileName(safePrefix + sequenceText, extension);
                if (string.IsNullOrWhiteSpace(baseName))
                {
                    StatusMessage = "檔名不能為空";
                    return;
                }

                if (ContainsInvalidFileNameChars(baseName))
                {
                    StatusMessage = "檔名包含非法字元";
                    return;
                }

                if (string.Equals(baseName, ".", StringComparison.Ordinal) ||
                    string.Equals(baseName, "..", StringComparison.Ordinal))
                {
                    StatusMessage = "檔名無效";
                    return;
                }

                if (baseName.EndsWith(".", StringComparison.Ordinal))
                {
                    StatusMessage = "檔名不能以點結尾";
                    return;
                }

                var newPath = Path.Combine(directory, baseName + extension);
                renameItems.Add(new RenameItem(image, image.FilePath, newPath));
            }

            var comparer = StringComparer.OrdinalIgnoreCase;
            var newPathSet = new HashSet<string>(comparer);
            foreach (var item in renameItems)
            {
                if (!newPathSet.Add(item.NewPath))
                {
                    StatusMessage = "批次重新命名失敗: 目標檔名重複";
                    return;
                }
            }

            var pathsToBeFreed = new HashSet<string>(
                renameItems
                    .Where(item => !string.Equals(item.OldPath, item.NewPath, StringComparison.OrdinalIgnoreCase))
                    .Select(item => item.OldPath),
                comparer);

            foreach (var item in renameItems)
            {
                if (string.Equals(item.OldPath, item.NewPath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (File.Exists(item.NewPath) && !pathsToBeFreed.Contains(item.NewPath))
                {
                    StatusMessage = "已存在同名檔案";
                    return;
                }
            }

            var itemsToRename = renameItems
                .Where(item => !string.Equals(item.OldPath, item.NewPath, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (itemsToRename.Count == 0)
            {
                StatusMessage = "檔名無變化";
                return;
            }

            var shouldResumeWatcher = IsFolderPath(CurrentFolderPath);
            if (shouldResumeWatcher)
            {
                _fileWatcher.StopWatching();
            }

            try
            {
                foreach (var item in itemsToRename)
                {
                    item.TempPath = CreateTempRenamePath(item.OldPath);
                    File.Move(item.OldPath, item.TempPath);
                }

                foreach (var item in itemsToRename)
                {
                    if (string.IsNullOrWhiteSpace(item.TempPath))
                    {
                        continue;
                    }

                    File.Move(item.TempPath, item.NewPath);
                    ApplyFileRename(item.Image, item.OldPath, item.NewPath);
                }

                StatusMessage = $"已批次重新命名 {itemsToRename.Count} 張";
            }
            catch (Exception ex)
            {
                StatusMessage = $"批次重新命名失敗: {ex.Message}";
            }
            finally
            {
                if (shouldResumeWatcher && IsFolderPath(CurrentFolderPath))
                {
                    _fileWatcher.WatchFolder(
                        CurrentFolderPath,
                        includeSubfolders: Settings.ScanSubfoldersEnabled,
                        maxSubfolderDepth: Settings.ScanSubfoldersDepth);
                }
            }
        }

        public void ApplyBatchZip(IReadOnlyList<ImageInfo> images, string zipPath, int skippedCount)
        {
            if (images == null || images.Count == 0)
            {
                StatusMessage = "沒有可壓縮的圖片";
                return;
            }

            if (string.IsNullOrWhiteSpace(zipPath))
            {
                StatusMessage = "壓縮包路徑無效";
                return;
            }

            var targets = images.Where(IsZipEligibleImage).ToList();
            if (targets.Count == 0)
            {
                StatusMessage = "沒有可壓縮的圖片";
                return;
            }

            var outputDirectory = Path.GetDirectoryName(zipPath);
            if (!string.IsNullOrWhiteSpace(outputDirectory) && !Directory.Exists(outputDirectory))
            {
                Directory.CreateDirectory(outputDirectory);
            }

            var addedCount = 0;
            var skippedMissing = 0;
            var usedEntries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                using var stream = new FileStream(zipPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
                using var archive = new ZipArchive(stream, ZipArchiveMode.Create);

                foreach (var image in targets)
                {
                    if (string.IsNullOrWhiteSpace(image.FilePath) || !File.Exists(image.FilePath))
                    {
                        skippedMissing++;
                        continue;
                    }

                    var entryName = GetZipEntryName(image);
                    if (string.IsNullOrWhiteSpace(entryName))
                    {
                        entryName = Path.GetFileName(image.FilePath);
                    }

                    entryName = NormalizeZipEntryName(entryName);
                    entryName = EnsureUniqueEntryName(entryName, usedEntries);
                    archive.CreateEntryFromFile(image.FilePath, entryName, CompressionLevel.Optimal);
                    addedCount++;
                }
            }
            catch (Exception ex)
            {
                StatusMessage = $"批次壓縮失敗: {ex.Message}";
                return;
            }

            if (addedCount == 0)
            {
                try
                {
                    if (File.Exists(zipPath))
                    {
                        File.Delete(zipPath);
                    }
                }
                catch
                {
                }

                StatusMessage = "沒有可壓縮的圖片";
                return;
            }

            var totalSkipped = skippedCount + skippedMissing;
            var archiveName = Path.GetFileName(zipPath);
            StatusMessage = totalSkipped > 0
                ? $"已建立壓縮包: {archiveName}，已跳過 {totalSkipped} 張"
                : $"已建立壓縮包: {archiveName}";
        }

        private static bool IsRenamableImage(ImageInfo image)
        {
            if (image == null)
            {
                return false;
            }

            if (image.SourceKind != ImageSourceKind.File)
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(image.FilePath))
            {
                return false;
            }

            return File.Exists(image.FilePath);
        }

        private static bool IsZipEligibleImage(ImageInfo image)
        {
            return IsRenamableImage(image);
        }

        private static string FormatSequenceNumber(int value, int padding)
        {
            return padding > 0
                ? value.ToString("D" + padding, CultureInfo.InvariantCulture)
                : value.ToString(CultureInfo.InvariantCulture);
        }

        private static string CreateTempRenamePath(string originalPath)
        {
            var directory = Path.GetDirectoryName(originalPath) ?? string.Empty;
            var extension = Path.GetExtension(originalPath);

            string tempPath;
            do
            {
                tempPath = Path.Combine(directory, $".__iv_tmp_{Guid.NewGuid():N}{extension}");
            } while (File.Exists(tempPath));

            return tempPath;
        }

        private sealed class RenameItem
        {
            public RenameItem(ImageInfo image, string oldPath, string newPath)
            {
                Image = image;
                OldPath = oldPath;
                NewPath = newPath;
            }

            public ImageInfo Image { get; }
            public string OldPath { get; }
            public string NewPath { get; }
            public string? TempPath { get; set; }
        }

        private string GetZipEntryName(ImageInfo image)
        {
            if (!string.IsNullOrWhiteSpace(image.RelativePath) &&
                !Path.IsPathRooted(image.RelativePath) &&
                !image.RelativePath.StartsWith("..", StringComparison.Ordinal))
            {
                return NormalizeZipEntryName(image.RelativePath);
            }

            var filePath = image.FilePath ?? string.Empty;
            return NormalizeZipEntryName(Path.GetFileName(filePath));
        }

        private static string NormalizeZipEntryName(string entryName)
        {
            var normalized = (entryName ?? string.Empty).Replace('\\', '/');
            while (normalized.StartsWith("/", StringComparison.Ordinal))
            {
                normalized = normalized.Substring(1);
            }

            return normalized;
        }

        private static string EnsureUniqueEntryName(string entryName, HashSet<string> usedEntries)
        {
            if (usedEntries.Add(entryName))
            {
                return entryName;
            }

            var normalized = entryName.Replace('\\', '/');
            var slashIndex = normalized.LastIndexOf('/');
            var directory = slashIndex >= 0 ? normalized.Substring(0, slashIndex + 1) : string.Empty;
            var fileName = slashIndex >= 0 ? normalized.Substring(slashIndex + 1) : normalized;
            var extension = Path.GetExtension(fileName);
            var baseName = Path.GetFileNameWithoutExtension(fileName);

            var counter = 2;
            string candidate;
            do
            {
                candidate = $"{directory}{baseName} ({counter}){extension}";
                counter++;
            } while (!usedEntries.Add(candidate));

            return candidate;
        }

        [RelayCommand]
        private async Task SelectFromWaterfall(int index)
        {
            if (index < 0 || index >= Images.Count)
                return;

            try
            {
                _suppressIndexChangeHandling = true;
                CurrentIndex = index;
            }
            finally
            {
                _suppressIndexChangeHandling = false;
            }

            CurrentViewMode = ViewMode.Single;
            OnPropertyChanged(nameof(IsDoublePage));
            OnPropertyChanged(nameof(IsMangaMode));
            OnPropertyChanged(nameof(IsSingleMode));

            await LoadCurrentImage();
            ShowWaterfallView = false;
            ReturnToWaterfallOnEscape = true;
        }

        [RelayCommand]
        private void ToggleToolbar()
        {
            Settings.ShowToolbar = !Settings.ShowToolbar;
        }

        [RelayCommand]
        private void ToggleStatusBar()
        {
            Settings.ShowStatusBar = !Settings.ShowStatusBar;
        }

        [RelayCommand]
        private async Task DeleteImage()
        {
            async Task RefreshAfterDeleteAsync(int preferredIndex)
            {
                foreach (var img in Images)
                {
                    img.IsSelected = false;
                }

                if (Images.Count > 0)
                {
                    try
                    {
                        _suppressIndexChangeHandling = true;
                        var targetIndex = preferredIndex < 0 ? 0 : Math.Min(preferredIndex, Images.Count - 1);
                        CurrentIndex = targetIndex;
                    }
                    finally
                    {
                        _suppressIndexChangeHandling = false;
                    }

                    await LoadCurrentImage();
                }
                else
                {
                    CurrentImage = null;
                    DisplayImage = null;
                    CurrentIndex = -1;
                    UpdateEmptyState();
                }

                OnPropertyChanged(nameof(HasImages));
                OnPropertyChanged(nameof(PositionText));
            }

            var selected = Images.Select((img, idx) => new { img, idx })
                                 .Where(x => x.img.IsSelected && File.Exists(x.img.FilePath))
                                 .ToList();

            if (selected.Count > 0)
            {
                var result = MessageBox.Show(
                    $"確定要刪除選中的 {selected.Count} 張圖片嗎？",
                    "確認刪除",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                if (result == MessageBoxResult.Yes)
                {
                    try
                    {
                        foreach (var item in selected.OrderByDescending(x => x.idx))
                        {
                            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
                                item.img.FilePath,
                                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                            Images.RemoveAt(item.idx);
                        }

                        await RefreshAfterDeleteAsync(CurrentIndex);
                        StatusMessage = "已刪除到回收站";
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"刪除失敗: {ex.Message}", "錯誤", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                }
                return;
            }

            if (CurrentImage == null)
            {
                StatusMessage = "沒有可刪除的圖片";
                return;
            }

            if (string.IsNullOrWhiteSpace(CurrentImage.FilePath) || !File.Exists(CurrentImage.FilePath))
            {
                StatusMessage = "檔案不存在，無法刪除";
                return;
            }

            var current = CurrentImage;
            var currentIndex = CurrentIndex;
            var confirmSingle = MessageBox.Show(
                $"確定要刪除當前圖片“{current.FileName}”嗎？",
                "確認刪除",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirmSingle != MessageBoxResult.Yes)
            {
                return;
            }

            try
            {
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
                    current.FilePath,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);

                if (currentIndex >= 0 && currentIndex < Images.Count)
                {
                    Images.RemoveAt(currentIndex);
                }
                else
                {
                    Images.Remove(current);
                }

                await RefreshAfterDeleteAsync(currentIndex);
                StatusMessage = "已刪除到回收站";
            }
            catch (Exception ex)
            {
                MessageBox.Show($"刪除失敗: {ex.Message}", "錯誤", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private bool TryGetRenamableCurrentImage(out ImageInfo image, out string? message)
        {
            image = CurrentImage!;
            message = null;

            if (image == null)
            {
                message = "沒有可重新命名的圖片";
                return false;
            }

            if (image.SourceKind != ImageSourceKind.File)
            {
                message = "壓縮包內圖片、PDF 頁面不可重新命名";
                return false;
            }

            if (string.IsNullOrWhiteSpace(image.FilePath))
            {
                message = "檔案路徑無效";
                return false;
            }

            if (!File.Exists(image.FilePath))
            {
                message = "檔案不存在";
                return false;
            }

            return true;
        }

        private static string NormalizeRenameFileName(string input, string extension)
        {
            var name = (input ?? string.Empty).Trim();
            name = Path.GetFileName(name);

            if (!string.IsNullOrEmpty(extension) &&
                name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                name = name.Substring(0, name.Length - extension.Length);
            }

            return name;
        }

        private static bool ContainsInvalidFileNameChars(string name)
        {
            return name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0;
        }

        private bool ApplyFileRename(ImageInfo image, string oldPath, string newPath)
        {
            var filterOptions = GetFilterOptions();
            if (!_imageService.PassesFolderFilters(newPath, filterOptions, out _))
            {
                RemoveImageFromCollection(image);
                return false;
            }

            var relativePath = GetFolderScanRelativePath(newPath);
            FileInfo? fileInfo = null;
            try
            {
                fileInfo = new FileInfo(newPath);
            }
            catch
            {
            }

            image.UpdateFilePath(newPath, relativePath, fileInfo);

            _imageService.RenameCacheKey(oldPath, newPath);
            UpdateBookmarksForRename(oldPath, newPath, image.FileName);
            UpdateRecentFilesForRename(oldPath, newPath);
            Settings.Save();
            RefreshBookmarkStates();
            return true;
        }

        private void UpdateBookmarksForRename(string oldPath, string newPath, string displayName)
        {
            if (Settings.Bookmarks == null || Settings.Bookmarks.Count == 0)
            {
                return;
            }

            var updated = false;
            foreach (var bookmark in Settings.Bookmarks)
            {
                if (bookmark.Type != BookmarkType.Image)
                {
                    continue;
                }

                if (!string.Equals(bookmark.FilePath, oldPath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                bookmark.FilePath = newPath;
                bookmark.Name = displayName;
                bookmark.SortKey = displayName;
                updated = true;
            }

            if (!updated)
            {
                return;
            }

            var deduped = new List<Bookmark>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var bookmark in Settings.Bookmarks)
            {
                if (bookmark.Type == BookmarkType.Image)
                {
                    if (!seen.Add(bookmark.FilePath))
                    {
                        continue;
                    }
                }

                deduped.Add(bookmark);
            }

            Settings.Bookmarks = deduped;
        }

        private void UpdateRecentFilesForRename(string oldPath, string newPath)
        {
            if (Settings.RecentFiles == null || Settings.RecentFiles.Count == 0)
            {
                return;
            }

            var updated = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in Settings.RecentFiles)
            {
                var candidate = string.Equals(entry, oldPath, StringComparison.OrdinalIgnoreCase)
                    ? newPath
                    : entry;

                if (seen.Add(candidate))
                {
                    updated.Add(candidate);
                }
            }

            Settings.RecentFiles = updated;
        }

        private void RemoveImageFromCollection(ImageInfo image)
        {
            var wasCurrentIndex = Images.IndexOf(image);
            Images.Remove(image);

            if (wasCurrentIndex == CurrentIndex && Images.Count > 0)
            {
                try
                {
                    _suppressIndexChangeHandling = true;
                    CurrentIndex = Math.Min(wasCurrentIndex, Images.Count - 1);
                }
                finally
                {
                    _suppressIndexChangeHandling = false;
                }

                _ = LoadCurrentImage();
            }
            else if (Images.Count == 0)
            {
                CurrentImage = null;
                DisplayImage = null;
                CurrentIndex = -1;
            }

            OnPropertyChanged(nameof(HasImages));
            OnPropertyChanged(nameof(PositionText));
            UpdateEmptyState();
        }

        public async Task LoadImageFromPath(string filePath)
        {
            await _openPathGate.WaitAsync();
            try
            {
                await LoadImageFromPathCore(filePath);
            }
            finally
            {
                _openPathGate.Release();
            }
        }

        private async Task LoadImageFromPathCore(string filePath)
        {
            filePath = Path.GetFullPath(filePath);
            if (!File.Exists(filePath))
            {
                MessageBox.Show("檔案不存在", "錯誤", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            if (IsAlreadyShowingPath(filePath))
            {
                return;
            }

            if (ImageService.IsSupportedPdf(filePath))
            {
                await LoadPdf(filePath);
                AddToRecentFiles(filePath);
                return;
            }
            if (ImageService.IsSupportedArchive(filePath))
            {
                await LoadArchive(filePath);
                AddToRecentFiles(filePath);
                return;
            }

            var folder = Path.GetDirectoryName(filePath);
            if (string.IsNullOrEmpty(folder)) return;

            await LoadFolder(folder, filePath);
            AddToRecentFiles(filePath);
        }

        private bool IsAlreadyShowingPath(string filePath)
        {
            if (CurrentImage?.SourceKind == ImageSourceKind.File &&
                string.Equals(CurrentImage.FilePath, filePath, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (CurrentImage?.SourceKind == ImageSourceKind.ZipEntry &&
                string.Equals(CurrentImage.ArchivePath, filePath, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return (ImageService.IsSupportedPdf(filePath) || ImageService.IsSupportedArchive(filePath)) &&
                   string.Equals(CurrentFolderPath, filePath, StringComparison.OrdinalIgnoreCase);
        }

        private void AddToRecentFiles(string filePath)
        {
            Settings.RecentFiles.Remove(filePath);
            Settings.RecentFiles.Insert(0, filePath);
            if (Settings.RecentFiles.Count > 20)
            {
                Settings.RecentFiles = Settings.RecentFiles.Take(20).ToList();
            }
            RequestSettingsSave();
        }

        private void RequestSettingsSave()
        {
            _settingsSaveTimer.Stop();
            _settingsSaveTimer.Start();
        }
        public async Task LoadPdf(string pdfPath)
        {
            if (!File.Exists(pdfPath)) return;

            try
            {
                IsBusyLoading = true;
                StatusMessage = "正在載入 PDF...";

                _thumbnailCts?.Cancel();
                lock (_thumbnailPriorityLock)
                {
                    _thumbnailPriorityKeys.Clear();
                }

                if (!string.IsNullOrWhiteSpace(CurrentFolderPath) && ImageService.IsSupportedPdf(CurrentFolderPath))
                {
                    _imageService.ClosePdf(CurrentFolderPath);
                }

                _preloadCts?.Cancel();
                _preloadCts = new CancellationTokenSource();

                _fileWatcher.StopWatching();

                Images = new ObservableCollection<ImageInfo>();
                CurrentImage = null;
                DisplayImage = null;
                SecondImage = null;
                SecondDisplayImage = null;
                CurrentIndex = -1;

                var pageList = new List<ImageInfo>();
                await Task.Run(() =>
                {
                    pageList.AddRange(_imageService.ScanPdf(pdfPath));
                });

                Images = new ObservableCollection<ImageInfo>(pageList);

                CurrentFolderPath = pdfPath;

                if (Images.Count > 0)
                {
                    var targetIndex = 0;

                    if (Settings.RememberReadingPosition &&
                        Settings.ReadingPositions.TryGetValue(pdfPath, out var lastIndex))
                    {
                        targetIndex = Math.Min(lastIndex, Images.Count - 1);
                    }

                    PrepareMangaReadingRatio(pdfPath, targetIndex, restored: true);

                    try
                    {
                        _suppressIndexChangeHandling = true;
                        CurrentIndex = targetIndex;
                    }
                    finally
                    {
                        _suppressIndexChangeHandling = false;
                    }

                    await LoadCurrentImage();
                    RefreshViewStateAfterLoad();

                    IsBusyLoading = false;
                    OnPropertyChanged(nameof(HasImages));
                    OnPropertyChanged(nameof(PositionText));
                    UpdateEmptyState();

                    StatusMessage = $"已載入 PDF，共 {Images.Count} 頁";
                    PrioritizeThumbnailLoading(GetCurrentThumbnailWindow());
                }
                else
                {
                    StatusMessage = "PDF 中沒有可顯示的頁面";
                    IsBusyLoading = false;
                    UpdateEmptyState();
                }
            }
            catch (Exception ex)
            {
                StatusMessage = $"載入 PDF 失敗: {ex.Message}";
                IsBusyLoading = false;
                UpdateEmptyState();
            }
        }

        public async Task LoadArchive(string archivePath)
        {
            if (!File.Exists(archivePath)) return;

            try
            {
                _thumbnailCts?.Cancel();
                if (!string.IsNullOrWhiteSpace(CurrentFolderPath) && ImageService.IsSupportedPdf(CurrentFolderPath))
                {
                    _imageService.ClosePdf(CurrentFolderPath);
                }

                _imageService.ResetArchivePasswordCancellation(archivePath);
                IsBusyLoading = true;

                if (Settings.ArchiveLoadStrategy == ArchiveLoadStrategy.TempExtractLru)
                {
                    StatusMessage = "正在掃描壓縮包（臨時目錄快取/LRU）...";
                }
                else
                {
                    StatusMessage = "正在掃描壓縮包...";
                }

                _preloadCts?.Cancel();
                _preloadCts = new CancellationTokenSource();

                _fileWatcher.StopWatching();

                Images.Clear();
                CurrentImage = null;
                DisplayImage = null;
                SecondImage = null;
                SecondDisplayImage = null;
                CurrentIndex = -1;

                var imageList = new List<ImageInfo>();
                await Task.Run(() =>
                {
                    imageList.AddRange(_imageService.ScanArchive(archivePath));
                });

                Images = new ObservableCollection<ImageInfo>(imageList);

                CurrentFolderPath = archivePath;

                if (Images.Count > 0)
                {
                    var targetIndex = 0;

                    if (Settings.RememberReadingPosition &&
                        Settings.ReadingPositions.TryGetValue(archivePath, out var lastIndex))
                    {
                        targetIndex = Math.Min(lastIndex, Images.Count - 1);
                    }

                    PrepareMangaReadingRatio(archivePath, targetIndex, restored: true);

                    try
                    {
                        _suppressIndexChangeHandling = true;
                        CurrentIndex = targetIndex;
                    }
                    finally
                    {
                        _suppressIndexChangeHandling = false;
                    }

                    await LoadCurrentImage();

                    if (_imageService.IsArchivePasswordCancelled(archivePath))
                    {
                        Images.Clear();
                        CurrentImage = null;
                        DisplayImage = null;
                        SecondImage = null;
                        SecondDisplayImage = null;
                        CurrentIndex = -1;
                        CurrentFolderPath = string.Empty;

                        IsBusyLoading = false;
                        UpdateEmptyState();
                        StatusMessage = "已取消輸入密碼";
                        return;
                    }
                    RefreshViewStateAfterLoad();

                    IsBusyLoading = false;
                    OnPropertyChanged(nameof(HasImages));
                    OnPropertyChanged(nameof(PositionText));
                    UpdateEmptyState();

                    StatusMessage = $"已載入 {Images.Count} 張圖片，正在生成縮圖...";
                    _ = LoadThumbnailsAsync();
                }
                else
                {
                    StatusMessage = "壓縮包中沒有圖片";
                    IsBusyLoading = false;
                    UpdateEmptyState();
                }
            }
            catch (OperationCanceledException)
            {
                StatusMessage = "載入已取消";
                IsBusyLoading = false;
                UpdateEmptyState();
            }
            catch (Exception ex)
            {
                StatusMessage = $"載入失敗: {ex.Message}";
                IsBusyLoading = false;
                UpdateEmptyState();
            }
        }

        public async Task LoadFolder(string folderPath, string? preferredFilePath = null)
        {
            if (!Directory.Exists(folderPath)) return;

            try
            {
                _thumbnailCts?.Cancel();
                if (!string.IsNullOrWhiteSpace(CurrentFolderPath) && ImageService.IsSupportedPdf(CurrentFolderPath))
                {
                    _imageService.ClosePdf(CurrentFolderPath);
                }

                IsBusyLoading = true;
                StatusMessage = "正在掃描資料夾...";

                _preloadCts?.Cancel();
                _preloadCts = new CancellationTokenSource();

                _fileWatcher.StopWatching();
                Images.Clear();
                CurrentImage = null;
                DisplayImage = null;
                SecondImage = null;
                SecondDisplayImage = null;
                CurrentIndex = -1;

                var includeSubfolders = Settings.ScanSubfoldersEnabled;
                var maxSubfolderDepth = Settings.ScanSubfoldersDepth;
                var filterOptions = GetFilterOptions();
                var scanTask = Task.Run(() => _imageService.ScanFolder(
                    folderPath,
                    includeSubfolders: includeSubfolders,
                    maxSubfolderDepth: maxSubfolderDepth,
                    filterOptions: filterOptions).ToList());

                if (!string.IsNullOrWhiteSpace(preferredFilePath) &&
                    ImageService.IsSupportedImage(preferredFilePath) &&
                    File.Exists(preferredFilePath))
                {
                    await ShowPreferredImageBeforeScanAsync(folderPath, preferredFilePath, scanTask);
                }

                var imageList = await scanTask;

                Images = new ObservableCollection<ImageInfo>(imageList);

                CurrentFolderPath = folderPath;

                _fileWatcher.WatchFolder(
                    folderPath,
                    includeSubfolders: Settings.ScanSubfoldersEnabled,
                    maxSubfolderDepth: Settings.ScanSubfoldersDepth);

                if (Images.Count > 0)
                {
                    var targetIndex = 0;
                    var hasPreferredIndex = false;

                    if (!string.IsNullOrWhiteSpace(preferredFilePath))
                    {
                        targetIndex = imageList.FindIndex(img =>
                            string.Equals(img.FilePath, preferredFilePath, StringComparison.OrdinalIgnoreCase));
                        hasPreferredIndex = targetIndex >= 0;
                        if (!hasPreferredIndex)
                        {
                            targetIndex = 0;
                        }
                    }

                    if (!hasPreferredIndex && Settings.RememberReadingPosition &&
                        Settings.ReadingPositions.TryGetValue(folderPath, out var lastIndex))
                    {
                        targetIndex = Math.Min(lastIndex, Images.Count - 1);
                    }

                    PrepareMangaReadingRatio(folderPath, targetIndex, restored: !hasPreferredIndex);

                    try
                    {
                        _suppressIndexChangeHandling = true;
                        CurrentIndex = targetIndex;
                    }
                    finally
                    {
                        _suppressIndexChangeHandling = false;
                    }

                    await LoadCurrentImage();
                    RefreshViewStateAfterLoad();

                    IsBusyLoading = false;
                    OnPropertyChanged(nameof(HasImages));
                    OnPropertyChanged(nameof(PositionText));
                    UpdateEmptyState();

                    StatusMessage = $"已載入 {Images.Count} 張圖片，正在生成縮圖...";

                    _ = LoadThumbnailsAsync();

                    if (!Settings.RecentFiles.Contains(folderPath))
                    {
                        Settings.RecentFiles.Insert(0, folderPath);
                        if (Settings.RecentFiles.Count > 10)
                        {
                            Settings.RecentFiles.RemoveAt(Settings.RecentFiles.Count - 1);
                        }
                        Settings.Save();
                    }
                }
                else
                {
                    StatusMessage = "資料夾中沒有圖片";
                    IsBusyLoading = false;
                    UpdateEmptyState();
                }
            }
            catch (Exception ex)
            {
                StatusMessage = $"載入失敗: {ex.Message}";
                IsBusyLoading = false;
                UpdateEmptyState();
            }
        }

        private async Task ShowPreferredImageBeforeScanAsync(
            string folderPath,
            string preferredFilePath,
            Task scanTask)
        {
            var earlyImage = ImageInfo.FromFile(preferredFilePath);
            CurrentFolderPath = folderPath;
            Images = new ObservableCollection<ImageInfo>(new[] { earlyImage });

            try
            {
                _suppressIndexChangeHandling = true;
                CurrentIndex = 0;
            }
            finally
            {
                _suppressIndexChangeHandling = false;
            }

            try
            {
                _suppressReadingPositionSave = true;
                await LoadCurrentImage();
            }
            finally
            {
                _suppressReadingPositionSave = false;
            }

            if (DisplayImage == null || scanTask.IsCompleted ||
                !ReferenceEquals(CurrentImage, earlyImage))
            {
                return;
            }

            RefreshViewStateAfterLoad();
            IsBusyLoading = false;
            OnPropertyChanged(nameof(HasImages));
            OnPropertyChanged(nameof(PositionText));
            UpdateEmptyState();
            StatusMessage = "正在掃描資料夾...";
        }

        private void RefreshViewStateAfterLoad()
        {
            if (Images.Count == 0)
            {
                return;
            }

            OnPropertyChanged(nameof(CurrentViewMode));
            OnPropertyChanged(nameof(IsDoublePage));
            OnPropertyChanged(nameof(IsMangaMode));
            OnPropertyChanged(nameof(IsSingleMode));
            OnPropertyChanged(nameof(ShowWaterfallView));

        }

        private async Task LoadThumbnailsAsync()
        {
            _thumbnailCts?.Cancel();
            _thumbnailCts = new CancellationTokenSource();
            var token = _thumbnailCts.Token;

            try
            {
                HashSet<string> priorityKeys;
                lock (_thumbnailPriorityLock)
                {
                    priorityKeys = new HashSet<string>(_thumbnailPriorityKeys, StringComparer.Ordinal);
                }

                var pendingImages = Images
                    .Select((image, index) => new { Image = image, Index = index })
                    .Where(item => item.Image.Thumbnail == null)
                    .OrderBy(item => priorityKeys.Contains(item.Image.CacheKey) ? 0 : 1)
                    .ThenBy(item => CurrentIndex >= 0 ? Math.Abs(item.Index - CurrentIndex) : item.Index)
                    .ThenBy(item => item.Index)
                    .Select(item => item.Image)
                    .ToList();

                if (pendingImages.Count == 0)
                {
                    StatusMessage = $"{Images.Count} 張圖片已就緒";
                    return;
                }

                var nextIndex = new[] { -1 };
                var workerCount = Math.Min(2, pendingImages.Count);
                var tasks = Enumerable.Range(0, workerCount)
                    .Select(_ => LoadThumbnailWorkerAsync(pendingImages, token, nextIndex));

                await Task.WhenAll(tasks);

                if (!token.IsCancellationRequested)
                {
                    StatusMessage = $"{Images.Count} 張圖片已就緒";
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        public void PrioritizeThumbnailLoading(IReadOnlyList<ImageInfo> visibleImages)
        {
            if (visibleImages.Count == 0)
            {
                return;
            }

            var keys = visibleImages
                .Where(image => image.Thumbnail == null)
                .Select(image => image.CacheKey)
                .ToHashSet(StringComparer.Ordinal);

            if (keys.Count == 0)
            {
                return;
            }

            lock (_thumbnailPriorityLock)
            {
                if (_thumbnailPriorityKeys.SetEquals(keys))
                {
                    return;
                }

                _thumbnailPriorityKeys = keys;
            }

            _ = LoadPriorityThumbnailsAsync(visibleImages);
        }

        private bool IsCurrentPdfDocument()
        {
            return !string.IsNullOrWhiteSpace(CurrentFolderPath) &&
                   ImageService.IsSupportedPdf(CurrentFolderPath);
        }

        private IReadOnlyList<ImageInfo> GetCurrentThumbnailWindow()
        {
            if (Images.Count == 0)
            {
                return Array.Empty<ImageInfo>();
            }

            var center = Math.Clamp(CurrentIndex, 0, Images.Count - 1);
            var start = Math.Max(0, center - 3);
            var end = Math.Min(Images.Count - 1, center + 3);
            return Images.Skip(start).Take(end - start + 1).ToList();
        }

        private async Task LoadPriorityThumbnailsAsync(IReadOnlyList<ImageInfo> visibleImages)
        {
            var pendingImages = visibleImages
                .Where(image => image.Thumbnail == null)
                .Distinct()
                .Where(image =>
                {
                    lock (_thumbnailPriorityLock)
                    {
                        return _activePriorityThumbnailKeys.Add(image.CacheKey);
                    }
                })
                .OrderBy(image => CurrentIndex >= 0 ? Math.Abs(Images.IndexOf(image) - CurrentIndex) : 0)
                .ToList();

            if (pendingImages.Count == 0)
            {
                return;
            }

            var token = _thumbnailCts?.Token ?? CancellationToken.None;

            try
            {
                var tasks = pendingImages.Select(async image =>
                {
                    try
                    {
                        var priority = image.SourceKind == ImageSourceKind.PdfPage
                            ? PdfRenderPriority.High
                            : PdfRenderPriority.Thumbnail;
                        var thumbnail = await _imageService.LoadThumbnailAsync(
                            image,
                            Settings.ThumbnailSize,
                            token,
                            priority);
                        if (thumbnail != null && !token.IsCancellationRequested)
                        {
                            await Application.Current.Dispatcher.InvokeAsync(() =>
                            {
                                image.Thumbnail = thumbnail;
                                RecordOriginalSize(image, thumbnail);
                            }, DispatcherPriority.Background);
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
                        lock (_thumbnailPriorityLock)
                        {
                            _activePriorityThumbnailKeys.Remove(image.CacheKey);
                        }
                    }
                });

                await Task.WhenAll(tasks);
            }
            finally
            {
                lock (_thumbnailPriorityLock)
                {
                    foreach (var image in pendingImages)
                    {
                        _activePriorityThumbnailKeys.Remove(image.CacheKey);
                    }
                }
            }
        }

        private async Task LoadThumbnailWorkerAsync(
            IReadOnlyList<ImageInfo> pendingImages,
            CancellationToken token,
            int[] nextIndex)
        {
            while (!token.IsCancellationRequested)
            {
                var index = Interlocked.Increment(ref nextIndex[0]);
                if (index >= pendingImages.Count)
                {
                    return;
                }

                var image = pendingImages[index];
                if (image.Thumbnail != null)
                {
                    continue;
                }

                try
                {
                    var thumbnail = await _imageService.LoadThumbnailAsync(image, Settings.ThumbnailSize, token);

                    if (thumbnail != null && !token.IsCancellationRequested)
                    {
                        await Application.Current.Dispatcher.InvokeAsync(() =>
                        {
                            image.Thumbnail = thumbnail;
                            RecordOriginalSize(image, thumbnail);
                        }, DispatcherPriority.Background);
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch
                {
                }
            }
        }

        private async Task LoadCurrentImage()
        {
            if (CurrentIndex < 0 || CurrentIndex >= Images.Count)
                return;

            var requestId = Interlocked.Increment(ref _loadCurrentImageRequestId);
            var targetIndex = CurrentIndex;
            var targetImage = Images[targetIndex];

            try
            {

                IsImageLoading = true;

                _preloadCts?.Cancel();
                _preloadCts = new CancellationTokenSource();

                foreach (var img in Images)
                {
                    img.IsCurrent = false;
                }
                CurrentImage = targetImage;
                targetImage.IsCurrent = true;

                targetImage.IsBookmarked = Settings.Bookmarks.Any(b => b.Type == BookmarkType.Image &&
                                                                       b.FilePath == targetImage.CacheKey);

                 var loadToken = _preloadCts.Token;
                 ImageInfo? doublePageCandidate = null;
                 Task<BitmapSource?>? doublePageLoadTask = null;
                 if (CurrentViewMode == ViewMode.DoublePage && !targetImage.IsWide && targetIndex < Images.Count - 1)
                 {
                     doublePageCandidate = Images[targetIndex + 1];

                     if (!doublePageCandidate.IsWide)
                     {
                         doublePageLoadTask = LoadDisplayImageAsync(
                             doublePageCandidate,
                             loadToken,
                             PdfRenderPriority.Normal);
                     }
                 }

                 var newDisplay = await LoadDisplayImageAsync(
                     targetImage,
                     loadToken,
                     PdfRenderPriority.High);
                 if (doublePageLoadTask != null)
                 {
                     await doublePageLoadTask;
                 }

                 if (!IsCurrentImageLoadRequest(requestId, targetIndex, targetImage, loadToken))
                 {
                     return;
                 }

                 if (newDisplay != null)
                 {
                     targetImage.UpdateMetadata(newDisplay);
                     DisplayImage = newDisplay;
                     _ = UpdateExifAsync(targetImage, loadToken);

                     if (IsMangaMode)
                     {
                         SetMangaFullImage(targetImage, newDisplay);
                     }
                 }

                var wasAnimatedGif = IsCurrentAnimatedGif;
                if (targetImage.FileExtension == ".gif")
                {
                    int frameCount = 1;
                    byte[]? gifData = null;

                    if (targetImage.SourceKind == ImageSourceKind.File)
                    {
                        frameCount = ImageService.GetGifFrameCount(targetImage.FilePath);
                        if (frameCount > 1)
                        {
                            gifData = ImageService.LoadGifData(targetImage.FilePath);
                        }
                    }
                    else if (targetImage.SourceKind == ImageSourceKind.ZipEntry)
                    {
                        gifData = _imageService.LoadGifDataFromArchive(targetImage);
                        if (gifData != null)
                        {
                            frameCount = ImageService.GetGifFrameCount(gifData);
                        }
                    }

                    targetImage.UpdateGifMetadata(frameCount, gifData);

                    var canPlayAnimatedGif = targetImage.IsAnimatedGif && gifData is { Length: > 0 };
                    IsCurrentAnimatedGif = canPlayAnimatedGif;
                    CurrentGifData = canPlayAnimatedGif ? gifData : null;
                }
                else
                {
                    IsCurrentAnimatedGif = false;
                    CurrentGifData = null;
                }
                if (!IsCurrentImageLoadRequest(requestId, targetIndex, targetImage, loadToken))
                {
                    return;
                }

                if (IsCurrentAnimatedGif)
                {
                    if (!wasAnimatedGif && !_hasSavedViewStateBeforeAnimatedGif)
                    {
                        _fitToWindowBeforeAnimatedGif = FitToWindow;
                        _zoomLevelBeforeAnimatedGif = ZoomLevel;
                        _hasSavedViewStateBeforeAnimatedGif = true;
                    }

                    FitToWindow = false;
                    ZoomLevel = 1.0;
                }
                else if (wasAnimatedGif && _hasSavedViewStateBeforeAnimatedGif)
                {
                    ZoomLevel = _zoomLevelBeforeAnimatedGif;
                    FitToWindow = _fitToWindowBeforeAnimatedGif;
                    _hasSavedViewStateBeforeAnimatedGif = false;
                }
                if (CurrentViewMode == ViewMode.DoublePage &&
                    !targetImage.IsWide &&
                    doublePageCandidate != null &&
                    doublePageLoadTask != null)
                {
                    var newSecondDisplay = await doublePageLoadTask;
                    if (!IsCurrentImageLoadRequest(requestId, targetIndex, targetImage, loadToken))
                    {
                        return;
                    }

                    if (newSecondDisplay != null)
                    {
                        doublePageCandidate.UpdateMetadata(newSecondDisplay);
                        if (!doublePageCandidate.IsWide)
                        {
                            SecondImage = doublePageCandidate;
                            SecondDisplayImage = newSecondDisplay;
                        }
                        else
                        {
                            SecondImage = null;
                            SecondDisplayImage = null;
                        }
                    }
                    else
                    {
                        SecondImage = null;
                        SecondDisplayImage = null;
                    }
                }
                else
                {
                    SecondImage = null;
                    SecondDisplayImage = null;
                }
                if (IsMangaMode)
                {
                    RequestMangaViewportImages(targetIndex);
                }

                PreloadAdjacentImages();

                SaveReadingPosition(targetIndex, 0);
                StatusMessage = $"{targetImage.FileName} - {targetImage.DimensionsFormatted} - {targetImage.FileSizeFormatted}";
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                StatusMessage = $"載入失敗: {ex.Message}";
            }
            finally
            {
                if (requestId == Volatile.Read(ref _loadCurrentImageRequestId))
                {
                    IsImageLoading = false;
                    OnPropertyChanged(nameof(PositionText));
                }
            }
        }

        private bool IsCurrentImageLoadRequest(int requestId, int targetIndex, ImageInfo targetImage, CancellationToken token)
        {
            return !token.IsCancellationRequested &&
                   requestId == Volatile.Read(ref _loadCurrentImageRequestId) &&
                   targetIndex == CurrentIndex &&
                   ReferenceEquals(CurrentImage, targetImage);
        }

        private async Task UpdateExifAsync(ImageInfo imageInfo, CancellationToken cancellationToken)
        {
            try
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                var metadata = await Task.Run(
                    () => _imageService.ReadExifMetadata(imageInfo, cancellationToken),
                    cancellationToken);

                if (cancellationToken.IsCancellationRequested || !ReferenceEquals(CurrentImage, imageInfo))
                {
                    return;
                }

                imageInfo.UpdateExifMetadata(metadata);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"讀取 EXIF 失敗: {ex.Message}");
            }
        }

        private void PreloadAdjacentImages()
        {
            if (_preloadCts == null) return;

            var preloadCount = Settings.PreloadCount;

            var imagesToPreload = Images
                .Skip(Math.Max(0, CurrentIndex - preloadCount))
                .Take(preloadCount * 2 + 1)
                .Where(i => i != CurrentImage);
            if (CurrentImage != null && UsesFitDecode(CurrentImage))
            {
                var token = _preloadCts.Token;
                foreach (var image in imagesToPreload)
                {
                    if (token.IsCancellationRequested) break;
                    _ = LoadDisplayImageAsync(image, token, PdfRenderPriority.Normal);
                }
                return;
            }

            _imageService.PreloadImages(
                imagesToPreload,
                _preloadCts.Token,
                CurrentImage?.SourceKind == ImageSourceKind.PdfPage ? _pdfRenderTargetWidth : null,
                PdfRenderPriority.Normal);
        }

        private async Task LoadMangaModeImages()
        {
            try
            {
                StatusMessage = "正在載入漫畫模式...";
                RequestMangaViewportImages(CurrentIndex);
                await Task.CompletedTask;
                StatusMessage = "漫畫模式已就緒";
            }
            catch (OperationCanceledException)
            {
                StatusMessage = "載入已取消";
            }
            catch (Exception ex)
            {
                StatusMessage = $"載入失敗: {ex.Message}";
            }
            finally
            {
                IsBusyLoading = false;
            }
        }

        public async Task HandleFileDrop(string[] files)
        {
            if (files.Length == 0) return;

            var first = files[0];

            if (Directory.Exists(first))
            {
                await LoadFolder(first);
            }
            else if (File.Exists(first))
            {
                if (ImageService.IsSupportedPdf(first))
                {
                    await LoadPdf(first);
                }
                else if (ImageService.IsSupportedArchive(first))
                {
                    await LoadImageFromPath(first);
                }
                else if (ImageService.IsSupportedImage(first))
                {
                    await LoadImageFromPath(first);
                }
            }
        }

        private void UpdateEmptyState()
        {
            ShowEmptyState = !IsBusyLoading && !HasImages;
        }
        public void HandleMouseWheel(int delta, bool ctrlPressed)
        {
            if (Settings.ScrollWheelBehavior == ScrollWheelBehavior.Zoom || ctrlPressed)
            {
                if (delta < 0)
                    ZoomIn();
                else
                    ZoomOut();
            }
            else if (CurrentViewMode == ViewMode.Single || CurrentViewMode == ViewMode.DoublePage)
            {
                if (delta > 0)
                    GoPrevious();
                else
                    GoNext();
            }
        }

        private bool IsShuffleSlideshowEnabled => Settings.SlideshowShuffle && IsSingleMode;

        private void ResetSlideshowShuffleState()
        {
            _slideshowShuffleOrder = null;
            _slideshowShufflePositionByIndex = null;
            _slideshowShufflePosition = 0;
        }

        private void InitializeSlideshowShuffleOrder(int anchorIndex)
        {
            ResetSlideshowShuffleState();

            var count = Images.Count;
            if (count <= 0)
                return;

            if (anchorIndex < 0 || anchorIndex >= count)
                anchorIndex = 0;

            var order = new List<int>(count);
            for (var i = 0; i < count; i++)
            {
                if (i != anchorIndex)
                    order.Add(i);
            }

            ShuffleInPlace(order);
            order.Insert(0, anchorIndex);

            _slideshowShuffleOrder = order;
            _slideshowShufflePosition = 0;

            var positionByIndex = new int[count];
            for (var position = 0; position < order.Count; position++)
            {
                positionByIndex[order[position]] = position;
            }

            _slideshowShufflePositionByIndex = positionByIndex;
        }

        private void ShuffleInPlace(List<int> list)
        {
            for (var i = list.Count - 1; i > 0; i--)
            {
                var j = _slideshowRandom.Next(i + 1);
                (list[i], list[j]) = (list[j], list[i]);
            }
        }

        private void SyncSlideshowShufflePositionToIndex(int index)
        {
            if (!_slideshowTimer.IsEnabled || !IsSlideShowActive || !IsShuffleSlideshowEnabled)
                return;

            var count = Images.Count;
            if (count <= 0)
                return;

            if (_slideshowShuffleOrder == null ||
                _slideshowShufflePositionByIndex == null ||
                _slideshowShuffleOrder.Count != count ||
                _slideshowShufflePositionByIndex.Length != count)
            {
                InitializeSlideshowShuffleOrder(index);
                return;
            }

            if (index < 0 || index >= count)
                return;

            _slideshowShufflePosition = _slideshowShufflePositionByIndex[index];
        }

        private void AdvanceSlideshowShuffle()
        {
            var count = Images.Count;
            if (count <= 1)
                return;

            if (_slideshowShuffleOrder == null ||
                _slideshowShufflePositionByIndex == null ||
                _slideshowShuffleOrder.Count != count ||
                _slideshowShufflePositionByIndex.Length != count)
            {
                InitializeSlideshowShuffleOrder(CurrentIndex);
            }

            if (_slideshowShuffleOrder == null || _slideshowShuffleOrder.Count <= 1)
                return;

            if (_slideshowShufflePositionByIndex != null &&
                CurrentIndex >= 0 &&
                CurrentIndex < _slideshowShufflePositionByIndex.Length)
            {
                _slideshowShufflePosition = _slideshowShufflePositionByIndex[CurrentIndex];
            }

            var nextPosition = _slideshowShufflePosition + 1;
            if (nextPosition >= _slideshowShuffleOrder.Count)
            {
                InitializeSlideshowShuffleOrder(CurrentIndex);

                if (_slideshowShuffleOrder == null || _slideshowShuffleOrder.Count <= 1)
                    return;

                nextPosition = 1;
            }

            _slideshowShufflePosition = nextPosition;
            CurrentIndex = _slideshowShuffleOrder[nextPosition];
        }
        private void StartSlideShow()
        {
            if (!HasImages)
                return;

            if (IsShuffleSlideshowEnabled)
            {
                InitializeSlideshowShuffleOrder(CurrentIndex);
            }
            else
            {
                ResetSlideshowShuffleState();
            }

            IsSlideShowActive = true;

            _slideshowTimer.Interval = TimeSpan.FromSeconds(Settings.SlideshowInterval);
            _slideshowTimer.Start();
            StatusMessage = "幻燈片播放中...";

            if (!IsFullScreen)
            {
                IsFullScreen = true;
            }
        }
        private void StopSlideShow()
        {
            if (!IsSlideShowActive && !_slideshowTimer.IsEnabled)
                return;

            _slideshowTimer.Stop();
            IsSlideShowActive = false;
            ResetSlideshowShuffleState();
            StatusMessage = "幻燈片已停止";
        }

        private void SlideshowTimer_Tick(object? sender, EventArgs e)
        {
            if (IsShuffleSlideshowEnabled)
            {
                AdvanceSlideshowShuffle();
                return;
            }

                GoNext();
        }
        private string GetFolderScanRelativePath(string filePath)
        {
            if (string.IsNullOrWhiteSpace(CurrentFolderPath))
            {
                return filePath;
            }

            try
            {
                var relative = Path.GetRelativePath(CurrentFolderPath, filePath);
                if (relative.StartsWith("..", StringComparison.Ordinal))
                {
                    return filePath;
                }

                return relative;
            }
            catch
            {
                return filePath;
            }
        }

        private string GetFolderScanSortKey(ImageInfo image)
        {
            if (!string.IsNullOrWhiteSpace(image.RelativePath))
            {
                return image.RelativePath;
            }

            return GetFolderScanRelativePath(image.FilePath);
        }

        private void OnFileCreated(object? sender, FileSystemEventArgs e)
        {
            Application.Current.Dispatcher.Invoke(async () =>
            {
                var filterOptions = GetFilterOptions();
                if (!_imageService.PassesFolderFilters(e.FullPath, filterOptions, out _))
                {
                    return;
                }

                var newImage = ImageInfo.FromFile(e.FullPath);
                newImage.RelativePath = GetFolderScanRelativePath(e.FullPath);
                var newSortKey = newImage.RelativePath;

                var index = 0;
                var comparer = new NaturalStringComparer();
                while (index < Images.Count && comparer.Compare(GetFolderScanSortKey(Images[index]), newSortKey) < 0)
                {
                    index++;
                }
                Images.Insert(index, newImage);

                newImage.Thumbnail = await _imageService.LoadThumbnailAsync(newImage, Settings.ThumbnailSize);
                OnPropertyChanged(nameof(HasImages));
                OnPropertyChanged(nameof(PositionText));
                UpdateEmptyState();
                StatusMessage = $"已新增: {newImage.FileName}";
            });
        }

        private void OnFileDeleted(object? sender, FileSystemEventArgs e)
        {
            Application.Current.Dispatcher.Invoke(() =>
            {
                var image = Images.FirstOrDefault(i => i.FilePath == e.FullPath);
                if (image != null)
                {
                    var wasCurrentIndex = Images.IndexOf(image);
                    Images.Remove(image);

                    if (wasCurrentIndex == CurrentIndex && Images.Count > 0)
                    {
                        try
                        {
                            _suppressIndexChangeHandling = true;
                            CurrentIndex = Math.Min(wasCurrentIndex, Images.Count - 1);
                        }
                        finally
                        {
                            _suppressIndexChangeHandling = false;
                        }

                        _ = LoadCurrentImage();
                    }
                    else if (Images.Count == 0)
                    {
                        CurrentImage = null;
                        DisplayImage = null;
                        CurrentIndex = -1;
                    }

                    OnPropertyChanged(nameof(HasImages));
                    OnPropertyChanged(nameof(PositionText));
                    UpdateEmptyState();
                    StatusMessage = $"檔案已刪除: {Path.GetFileName(e.FullPath)}";
                }
            });
        }
        private void OnFileRenamed(object? sender, RenamedEventArgs e)
        {
            Application.Current.Dispatcher.Invoke(() =>
            {
                var image = Images.FirstOrDefault(i =>
                    string.Equals(i.FilePath, e.OldFullPath, StringComparison.OrdinalIgnoreCase));
                if (image == null)
                {
                    return;
                }

                if (ApplyFileRename(image, e.OldFullPath, e.FullPath))
                {
                    StatusMessage = $"檔案已重新命名: {image.FileName}";
                }
                else
                {
                    StatusMessage = $"檔案已重新命名並被過濾: {Path.GetFileName(e.FullPath)}";
                }
            });
        }
        public void SaveSettings()
        {
            Settings.Save();
        }

        public void Dispose()
        {
            Settings.PropertyChanged -= OnSettingsPropertyChanged;
            LanguageManager.Instance.LanguageChanged -= OnLanguageChanged;
            _imageService.ArchivePasswordCanceled -= OnArchivePasswordCanceled;

            _preloadCts?.Cancel();
            _preloadCts?.Dispose();

            _mangaViewportCts?.Cancel();
            _mangaViewportCts?.Dispose();

            _thumbnailCts?.Cancel();
            _thumbnailCts?.Dispose();
            _slideshowTimer.Stop();
            _settingsSaveTimer.Stop();

            _imageService.Dispose();
            _fileWatcher.Dispose();
            _openPathGate.Dispose();

            Settings.Save();
        }

    }
}
