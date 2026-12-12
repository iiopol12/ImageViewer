using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ImageViewer.Models
{
    public enum ViewMode
    {
        Single,
        Manga,
        DoublePage
    }

    public enum SingleDoubleBarLayout
    {
        Bottom,
        Side
    }

    public enum ArchiveLoadStrategy
    {
        Stream = 0,

        TempExtractLru = 1
    }

    public enum BackgroundColor
    {
        Black,
        White,
        Gray,
        DarkGray,
        Transparent,
        TransparentBlur
    }

    public enum ScrollWheelBehavior
    {
        Zoom,
        Navigate
    }

    public enum SmoothScrollMode
    {
        Linear,
        Ease
    }

    public enum SharpenScope
    {
        OnlyWhenZoomedIn,
        Always
    }

    public enum SidebarThumbnailMode
    {
        Large,
        List
    }

    public enum WaterfallLayoutMode
    {
        Masonry,
        Justified,
        Grid
    }

    public enum MapProvider
    {
        Amap,
        Google
    }

    public enum AppTheme
    {
        Dark,
        Light,
        SoftPink,
        HotRed,
        Ocean,
        Forest
    }

    public enum AppLanguage
    {
        ChineseSimplified = 0,
        English = 1,
        ChineseTraditional = 2
    }

    public enum BookmarkType
    {
        Image,
        Folder
    }

    public partial class AppSettings : ObservableObject
    {
        private static readonly string SettingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ImageViewer", "settings.json");

        [ObservableProperty]
        private ViewMode _defaultViewMode = ViewMode.Single;

        [ObservableProperty]
        private BackgroundColor _backgroundColor = BackgroundColor.DarkGray;

        [ObservableProperty]
        private ScrollWheelBehavior _scrollWheelBehavior = ScrollWheelBehavior.Zoom;

        [ObservableProperty]
        private MapProvider _mapProvider = MapProvider.Amap;

        [ObservableProperty]
        private bool _smoothScrollEnabled = true;

        [ObservableProperty]
        private SmoothScrollMode _smoothScrollMode = SmoothScrollMode.Linear;

        [ObservableProperty]
        private int _smoothScrollDurationMs = 150;

        [ObservableProperty]
        private bool _sharpenEnabled;

        [ObservableProperty]
        private double _sharpenStrength = 0.4;

        [ObservableProperty]
        private SharpenScope _sharpenScope = SharpenScope.OnlyWhenZoomedIn;

        [ObservableProperty]
        private int _slideshowInterval = 5;

        [ObservableProperty]
        private bool _slideshowShuffle;

        [ObservableProperty]
        private bool _scanSubfoldersEnabled;

        [ObservableProperty]
        private int _scanSubfoldersDepth = 1;

        [ObservableProperty]
        private bool _rememberWindowPosition = true;

        [ObservableProperty]
        private bool _rememberReadingPosition = true;

        [ObservableProperty]
        private bool _freezeDuringResize = true;

        [ObservableProperty]
        private AppTheme _theme = AppTheme.Dark;

        [ObservableProperty]
        private AppLanguage _language = AppLanguage.ChineseSimplified;

        [ObservableProperty]
        private double _windowLeft;

        [ObservableProperty]
        private double _windowTop;

        [ObservableProperty]
        private double _windowWidth = 1200;

        [ObservableProperty]
        private double _windowHeight = 800;

        [ObservableProperty]
        private bool _isMaximized;

        [ObservableProperty]
        private bool _showToolbar = true;

        [ObservableProperty]
        private bool _showStatusBar = true;

        [ObservableProperty]
        private bool _showSidebar = true;

        [ObservableProperty]
        private SingleDoubleBarLayout _singleModeBarLayout = SingleDoubleBarLayout.Bottom;

        [ObservableProperty]
        private SingleDoubleBarLayout _doublePageBarLayout = SingleDoubleBarLayout.Bottom;

        [ObservableProperty]
        private double _sidebarWidth = 220;

        [ObservableProperty]
        private SidebarThumbnailMode _sidebarThumbnailMode = SidebarThumbnailMode.Large;

        [ObservableProperty]
        private int _preloadCount = 3;

        [ObservableProperty]
        private int _thumbnailSize = 120;

        [ObservableProperty]
        private int _mangaDecodeWidth = 1600;

        [ObservableProperty]
        private ArchiveLoadStrategy _archiveLoadStrategy = ArchiveLoadStrategy.Stream;

        [ObservableProperty]
        private bool _filtersEnabled;

        [ObservableProperty]
        private bool _sizeFilterEnabled;

        [ObservableProperty]
        private int _minWidth;

        [ObservableProperty]
        private int _minHeight;

        [ObservableProperty]
        private int _maxWidth;

        [ObservableProperty]
        private int _maxHeight;

        [ObservableProperty]
        private bool _fileSizeFilterEnabled;

        [ObservableProperty]
        private int _minFileSizeKB;

        [ObservableProperty]
        private int _maxFileSizeMB;

        [ObservableProperty]
        private WaterfallLayoutMode _waterfallLayout = WaterfallLayoutMode.Masonry;

        [ObservableProperty]
        private double _waterfallItemSize = 220;

        [ObservableProperty]
        private bool _waterfallShowFileName;

        [ObservableProperty]
        private double _MangaGap = 4;

        [ObservableProperty]
        private double _mangaKeyboardScrollStep = 120;

        [ObservableProperty]
        private double _mangaAutoScrollSpeed = 100;

        [ObservableProperty]
        private int _mangaPageWidthPercent = 100;

        [ObservableProperty]
        private double _mangaZoom = 1.0;

        [ObservableProperty]
        private bool _showBottomBarInFullScreen = true;

        [ObservableProperty]
        private bool _showSidebarInMangaFullScreen = true;

        [ObservableProperty]
        private double _bottomBarHeight = 120;

        [ObservableProperty]
        private string _localSendPath = string.Empty;

        public List<Bookmark> Bookmarks { get; set; } = new();
        public Dictionary<string, int> ReadingPositions { get; set; } = new();

        public Dictionary<string, double> MangaReadingOffsets { get; set; } = new();
        public List<string> RecentFiles { get; set; } = new();

        private static Task<AppSettings>? _startupLoad;

        public static void BeginStartupLoad()
        {
            _startupLoad ??= Task.Run(Load);
        }

        public static AppSettings LoadForStartup()
        {
            return (_startupLoad ??= Task.FromResult(Load())).GetAwaiter().GetResult();
        }

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(SettingsPath))
                {
                    var json = File.ReadAllText(SettingsPath);
                    var settings = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
                    if (!Enum.IsDefined(settings.Language))
                    {
                        settings.Language = AppLanguage.ChineseSimplified;
                    }
                    if (settings.SidebarWidth == 200)
                    {
                        settings.SidebarWidth = 220;
                    }
                    else
                    {
                        settings.SidebarWidth = Math.Clamp(settings.SidebarWidth, 160, 360);
                    }
                    if (TryGetLegacySingleDoubleBarLayout(json, out var legacyLayout))
                    {
                        if (settings.SingleModeBarLayout == SingleDoubleBarLayout.Bottom &&
                            settings.DoublePageBarLayout == SingleDoubleBarLayout.Bottom)
                        {
                            settings.SingleModeBarLayout = legacyLayout;
                            settings.DoublePageBarLayout = legacyLayout;
                        }
                    }
                    return settings;
                }
            }
            catch { }
            return new AppSettings();
        }

        private static bool TryGetLegacySingleDoubleBarLayout(string json, out SingleDoubleBarLayout layout)
        {
            layout = SingleDoubleBarLayout.Bottom;
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("SingleDoubleBarLayout", out var element))
                {
                    return false;
                }

                if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var value))
                {
                    if (Enum.IsDefined(typeof(SingleDoubleBarLayout), value))
                    {
                        layout = (SingleDoubleBarLayout)value;
                        return true;
                    }
                    return false;
                }

                if (element.ValueKind == JsonValueKind.String)
                {
                    var text = element.GetString();
                    if (!string.IsNullOrWhiteSpace(text) &&
                        Enum.TryParse(text, ignoreCase: true, out SingleDoubleBarLayout parsed))
                    {
                        layout = parsed;
                        return true;
                    }
                }
            }
            catch
            {
            }

            return false;
        }

        private static readonly JsonSerializerOptions SaveJsonOptions = new() { WriteIndented = true };

        public void Save()
        {
            try
            {
                var directory = Path.GetDirectoryName(SettingsPath);
                if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var json = JsonSerializer.Serialize(this, SaveJsonOptions);
                File.WriteAllText(SettingsPath, json);
            }
            catch { }
        }
    }

    public class Bookmark
    {
        public string FilePath { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        public DateTime CreatedAt { get; set; } = DateTime.Now;

        public BookmarkType Type { get; set; } = BookmarkType.Image;

        public bool IsExpanded { get; set; } = true;

        public string SortKey { get; set; } = string.Empty;

        [JsonIgnore]
        public string Path
        {
            get => FilePath;
            set => FilePath = value;
        }

        [JsonIgnore]
        public string DisplayName
        {
            get => Name;
            set => Name = value;
        }

        [JsonIgnore]
        public DateTime AddedAt
        {
            get => CreatedAt;
            set => CreatedAt = value;
        }

        public int PageIndex { get; set; } = -1;

    }
}
