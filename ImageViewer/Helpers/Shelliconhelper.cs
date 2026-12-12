using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ImageViewer.Helpers
{
    public static class ShellIconHelper
    {

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SHGetFileInfo(
            string pszPath,
            uint dwFileAttributes,
            ref SHFILEINFO psfi,
            uint cbSizeFileInfo,
            uint uFlags);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
            public string szTypeName;
        }

        private const uint SHGFI_ICON = 0x000000100;
        private const uint SHGFI_LARGEICON = 0x000000000;
        private const uint SHGFI_SMALLICON = 0x000000001;
        private const uint SHGFI_USEFILEATTRIBUTES = 0x000000010;

        private const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;

        private static readonly string[] ImageExtensions = new[]
        {
            ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp",
            ".tiff", ".tif", ".ico", ".svg", ".heic", ".heif"
        };

        private static readonly ConcurrentDictionary<string, ImageSource> _iconCache = new();

        private static ImageSource? _genericFolderIcon;
        private static ImageSource? _imageFolderIcon;
        private static readonly object _genericIconLock = new();

        public static ImageSource GetGenericFolderIcon()
        {
            if (_genericFolderIcon != null)
                return _genericFolderIcon;

            lock (_genericIconLock)
            {
                if (_genericFolderIcon != null)
                    return _genericFolderIcon;

                try
                {
                    var shfi = new SHFILEINFO();
                    var result = SHGetFileInfo(
                        "folder",
                        FILE_ATTRIBUTE_DIRECTORY,
                        ref shfi,
                        (uint)Marshal.SizeOf(shfi),
                        SHGFI_ICON | SHGFI_LARGEICON | SHGFI_USEFILEATTRIBUTES);

                    if (result != IntPtr.Zero && shfi.hIcon != IntPtr.Zero)
                    {
                        var icon = Imaging.CreateBitmapSourceFromHIcon(
                            shfi.hIcon,
                            Int32Rect.Empty,
                            BitmapSizeOptions.FromEmptyOptions());
                        icon.Freeze();
                        _genericFolderIcon = icon;
                        DestroyIcon(shfi.hIcon);
                    }
                }
                catch
                {
                    _genericFolderIcon = CreatePlaceholderIcon(false);
                }

                return _genericFolderIcon ?? CreatePlaceholderIcon(false);
            }
        }

        public static ImageSource GetImageFolderIcon()
        {
            if (_imageFolderIcon != null)
                return _imageFolderIcon;

            lock (_genericIconLock)
            {
                if (_imageFolderIcon != null)
                    return _imageFolderIcon;

                _imageFolderIcon = CreatePlaceholderIcon(true);
                return _imageFolderIcon;
            }
        }

        public static async Task<ImageSource> GetFolderIconAsync(string folderPath)
        {
            if (string.IsNullOrEmpty(folderPath))
                return GetGenericFolderIcon();

            if (_iconCache.TryGetValue(folderPath, out var cachedIcon))
                return cachedIcon;

            return await Task.Run(() =>
            {
                try
                {
                    bool hasImages = FolderContainsImages(folderPath);

                    var shfi = new SHFILEINFO();
                    var result = SHGetFileInfo(
                        folderPath,
                        FILE_ATTRIBUTE_DIRECTORY,
                        ref shfi,
                        (uint)Marshal.SizeOf(shfi),
                        SHGFI_ICON | SHGFI_LARGEICON);

                    ImageSource icon;
                    if (result != IntPtr.Zero && shfi.hIcon != IntPtr.Zero)
                    {
                        icon = Imaging.CreateBitmapSourceFromHIcon(
                            shfi.hIcon,
                            Int32Rect.Empty,
                            BitmapSizeOptions.FromEmptyOptions());
                        icon.Freeze();
                        DestroyIcon(shfi.hIcon);
                    }
                    else
                    {
                        icon = hasImages ? GetImageFolderIcon() : GetGenericFolderIcon();
                    }

                    if (hasImages)
                    {
                        icon = AddImageIndicator(icon);
                    }

                    _iconCache.TryAdd(folderPath, icon);
                    return icon;
                }
                catch
                {
                }

                return GetGenericFolderIcon();
            });
        }

        private static bool FolderContainsImages(string folderPath)
        {
            try
            {
                if (!Directory.Exists(folderPath))
                    return false;

                var files = Directory.EnumerateFiles(folderPath, "*.*", SearchOption.TopDirectoryOnly)
                    .Take(20);

                foreach (var file in files)
                {
                    var ext = Path.GetExtension(file).ToLowerInvariant();
                    if (ImageExtensions.Contains(ext))
                    {
                        return true;
                    }
                }
            }
            catch
            {
            }

            return false;
        }

        private static ImageSource AddImageIndicator(ImageSource baseIcon)
        {
            try
            {
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                {
                    dc.DrawImage(baseIcon, new Rect(0, 0, 32, 32));

                    var indicatorBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(76, 175, 80));
                    var indicatorGeometry = new EllipseGeometry(new System.Windows.Point(26, 26), 6, 6);
                    dc.DrawGeometry(indicatorBrush, null, indicatorGeometry);

                    var imageBrush = new SolidColorBrush(Colors.White);
                    var imageGeometry = new RectangleGeometry(new Rect(23, 23, 6, 6), 1, 1);
                    dc.DrawGeometry(imageBrush, null, imageGeometry);
                }

                var rtb = new RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(visual);
                rtb.Freeze();
                return rtb;
            }
            catch
            {
                return baseIcon;
            }
        }

        public static ImageSource GetParentFolderIcon()
        {
            return CreateParentFolderIcon();
        }

        private static ImageSource CreateParentFolderIcon()
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(
                    new SolidColorBrush(System.Windows.Media.Color.FromArgb(0, 0, 0, 0)),
                    null,
                    new Rect(0, 0, 32, 32));

                var folderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 200, 100));
                var geometry = new PathGeometry();
                var figure = new PathFigure { StartPoint = new System.Windows.Point(4, 10) };
                figure.Segments.Add(new LineSegment(new System.Windows.Point(4, 26), true));
                figure.Segments.Add(new LineSegment(new System.Windows.Point(28, 26), true));
                figure.Segments.Add(new LineSegment(new System.Windows.Point(28, 10), true));
                figure.Segments.Add(new LineSegment(new System.Windows.Point(16, 10), true));
                figure.Segments.Add(new LineSegment(new System.Windows.Point(14, 6), true));
                figure.Segments.Add(new LineSegment(new System.Windows.Point(4, 6), true));
                figure.IsClosed = true;
                geometry.Figures.Add(figure);
                dc.DrawGeometry(folderBrush, null, geometry);

                var arrowPen = new System.Windows.Media.Pen(
                    new SolidColorBrush(System.Windows.Media.Color.FromRgb(50, 50, 50)),
                    2);
                arrowPen.StartLineCap = PenLineCap.Round;
                arrowPen.EndLineCap = PenLineCap.Round;

                dc.DrawLine(arrowPen, new System.Windows.Point(16, 20), new System.Windows.Point(16, 12));
                dc.DrawLine(arrowPen, new System.Windows.Point(16, 12), new System.Windows.Point(13, 15));
                dc.DrawLine(arrowPen, new System.Windows.Point(16, 12), new System.Windows.Point(19, 15));
            }

            var rtb = new RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);
            rtb.Freeze();
            return rtb;
        }

        private static ImageSource CreatePlaceholderIcon(bool hasImages)
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                var folderBrush = new SolidColorBrush(
                    hasImages
                    ? System.Windows.Media.Color.FromRgb(100, 200, 255)
                    : System.Windows.Media.Color.FromRgb(255, 200, 100)
                );

                var geometry = new PathGeometry();
                var figure = new PathFigure { StartPoint = new System.Windows.Point(4, 10) };
                figure.Segments.Add(new LineSegment(new System.Windows.Point(4, 26), true));
                figure.Segments.Add(new LineSegment(new System.Windows.Point(28, 26), true));
                figure.Segments.Add(new LineSegment(new System.Windows.Point(28, 10), true));
                figure.Segments.Add(new LineSegment(new System.Windows.Point(16, 10), true));
                figure.Segments.Add(new LineSegment(new System.Windows.Point(14, 6), true));
                figure.Segments.Add(new LineSegment(new System.Windows.Point(4, 6), true));
                figure.IsClosed = true;
                geometry.Figures.Add(figure);
                dc.DrawGeometry(folderBrush, null, geometry);

                if (hasImages)
                {
                    var imageBrush = new SolidColorBrush(Colors.White);
                    var imageRect = new Rect(14, 14, 8, 6);
                    dc.DrawRectangle(imageBrush, null, imageRect);

                    var detailPen = new System.Windows.Media.Pen(
                        new SolidColorBrush(System.Windows.Media.Color.FromRgb(100, 150, 200)),
                        1);
                    dc.DrawLine(detailPen, new System.Windows.Point(14, 20), new System.Windows.Point(18, 16));
                    dc.DrawLine(detailPen, new System.Windows.Point(18, 16), new System.Windows.Point(22, 20));

                    dc.DrawEllipse(
                        new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 200, 0)),
                        null,
                        new System.Windows.Point(19, 16),
                        1.5, 1.5);
                }
            }

            var rtb = new RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);
            rtb.Freeze();
            return rtb;
        }

        public static void ClearCache()
        {
            _iconCache.Clear();
        }

        public static async Task PreloadIconsAsync(string[] folderPaths)
        {
            var tasks = new Task[folderPaths.Length];
            for (int i = 0; i < folderPaths.Length; i++)
            {
                tasks[i] = GetFolderIconAsync(folderPaths[i]);
            }
            await Task.WhenAll(tasks);
        }
    }
}
