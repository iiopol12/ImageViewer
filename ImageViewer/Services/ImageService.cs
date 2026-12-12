using ImageViewer.Models;
using ImageViewer.Views;
using ImageViewer.Helpers;
using ImageMagick;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Media;

namespace ImageViewer.Services
{
    public class ImageService : IDisposable, IAsyncDisposable
    {

        private const int DefaultMaxExtractCacheFiles = 200;
        private const long DefaultMaxExtractCacheBytes = 512L * 1024 * 1024;

        private static readonly string[] BitmapImageExtensions =
        {
            ".jpg",
            ".jpeg",
            ".png",
            ".gif",
            ".bmp",
            ".webp",
            ".tiff",
            ".tif",
            ".ico",
            ".dng",
            ".cr2",
            ".cr3",
            ".nef",
            ".arw",
            ".raf",
            ".rw2",
            ".orf",
            ".pef",
            ".srw",
        };

        private static readonly string[] MagickNetExtensions =
        {
            ".avif", ".heic", ".heif", ".jxl", ".psd", ".tga", ".exr", ".dds", ".wp2"
        };

        private static readonly string[] ArchiveExtensions =
        {
            ".zip",
            ".cbz",
            ".rar",
            ".cbr",
        };

        private static readonly string[] PdfExtensions = { ".pdf" };

        private static readonly HashSet<string> PdfExtensionSet = new(PdfExtensions, StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> BitmapImageExtensionSet = new(BitmapImageExtensions, StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> SupportedExtensionSet = new(BitmapImageExtensions.Concat(MagickNetExtensions), StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> ArchiveExtensionSet = new(ArchiveExtensions, StringComparer.OrdinalIgnoreCase);

        public static IReadOnlyList<string> SupportedExtensions { get; } = SupportedExtensionSet.OrderBy(e => e).ToArray();
        public static IReadOnlyList<string> SupportedArchiveExtensions { get; } = ArchiveExtensionSet.OrderBy(e => e).ToArray();

        private readonly PdfService _pdfService = new();

        public static string OpenFileDialogFilter
        {
            get
            {
                var imagePatterns = string.Join(';', SupportedExtensions.Select(ext => $"*{ext}"));
                var archivePatterns = string.Join(';', SupportedArchiveExtensions.Select(ext => $"*{ext}"));
                var pdfPatterns = "*.pdf";
                var combinedPatterns = string.Join(';', new[] { imagePatterns, archivePatterns, pdfPatterns }
                    .Where(p => !string.IsNullOrWhiteSpace(p)));

                return $"所有支援的檔案|{combinedPatterns}|圖片檔案|{imagePatterns}|壓縮包|{archivePatterns}|PDF 文件|{pdfPatterns}|所有檔案|*.*";
            }
        }

        public static bool IsSupportedPdf(string filePath)
        {
            var ext = Path.GetExtension(filePath);
            return !string.IsNullOrWhiteSpace(ext) && PdfExtensionSet.Contains(ext);
        }
        public IEnumerable<ImageInfo> ScanPdf(string pdfPath)
        {
            return _pdfService.ScanPdf(pdfPath);
        }

        public ArchiveLoadStrategy ArchiveLoadStrategy { get; set; } = ArchiveLoadStrategy.Stream;

        private enum ArchiveBackend
        {
            ZipArchive = 0,
            SharpCompress = 1
        }

        private readonly ConcurrentDictionary<string, ArchiveBackend> _archiveBackendCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, string> _archivePasswordCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, object> _archivePasswordLocks = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, bool> _archivePasswordCancelled = new(StringComparer.OrdinalIgnoreCase);

        public event Action<string>? ArchivePasswordCanceled;

        private readonly string _archiveExtractSessionRoot =
            Path.Combine(Path.GetTempPath(), "ImageViewer", "ArchiveExtract", Guid.NewGuid().ToString("N"));

        private readonly object _archiveExtractCacheLock = new();
        private readonly LinkedList<ExtractCacheItem> _archiveExtractLru = new();
        private readonly Dictionary<string, LinkedListNode<ExtractCacheItem>> _archiveExtractIndex = new(StringComparer.Ordinal);
        private long _archiveExtractTotalBytes;

        private readonly ConcurrentDictionary<string, object> _archiveExtractLocks = new(StringComparer.Ordinal);

        private readonly LruCache<string, BitmapSource> _thumbnailCache;
        private readonly LruCache<string, BitmapSource> _imageCache;

        private readonly ConcurrentDictionary<string, CancellationTokenSource> _loadingTasks = new();
        private readonly ConcurrentDictionary<string, InFlightImageLoad> _inFlightImageLoads = new(StringComparer.Ordinal);
        private readonly object _lifetimeLock = new();
        private readonly CancellationTokenSource _disposeCts = new();
        private readonly Dictionary<long, TaskCompletionSource<bool>> _activeThumbnailLoads = new();
        private long _thumbnailLoadSequence;
        private Task? _disposeTask;
        private int _disposeState;

        private readonly SemaphoreSlim _loadSemaphore = new(4);

        private readonly int _maxCacheSize = 20;
        private readonly int _maxThumbnailCacheSize = 100;
        private const long MaxImageCacheBytes = 512L * 1024 * 1024;

        private sealed record InFlightImageLoad(CancellationTokenSource CancellationTokenSource, Task<BitmapSource?> Task);

        public ImageService()
        {
            _imageCache = new LruCache<string, BitmapSource>(
                _maxCacheSize,
                StringComparer.Ordinal,
                MaxImageCacheBytes,
                EstimateBitmapBytes);
            _thumbnailCache = new LruCache<string, BitmapSource>(_maxThumbnailCacheSize, StringComparer.Ordinal);
        }

        public static bool IsSupportedImage(string filePath)
        {
            var ext = Path.GetExtension(filePath);
            return !string.IsNullOrWhiteSpace(ext) && SupportedExtensionSet.Contains(ext);
        }

        public static bool IsSupportedArchive(string filePath)
        {
            var ext = Path.GetExtension(filePath);
            return !string.IsNullOrWhiteSpace(ext) && ArchiveExtensionSet.Contains(ext);
        }

        private static string GetArchiveExtension(string archivePath)
        {
            return Path.GetExtension(archivePath).ToLowerInvariant();
        }

        private static bool IsZipLikeArchive(string extension)
        {
            return extension is ".zip" or ".cbz";
        }

        private static bool IsRarLikeArchive(string extension)
        {
            return extension is ".rar" or ".cbr";
        }

        private ArchiveBackend GetArchiveBackend(string archivePath)
        {
            var ext = GetArchiveExtension(archivePath);
            if (IsRarLikeArchive(ext))
            {
                return ArchiveBackend.SharpCompress;
            }

            if (_archiveBackendCache.TryGetValue(archivePath, out var backend))
            {
                return backend;
            }

            return ArchiveBackend.ZipArchive;
        }

        private void ForceSharpCompressBackend(string archivePath)
        {
            _archiveBackendCache[archivePath] = ArchiveBackend.SharpCompress;
        }

        public void ResetArchivePasswordCancellation(string archivePath)
        {
            if (string.IsNullOrWhiteSpace(archivePath))
            {
                return;
            }

            _archivePasswordCancelled.TryRemove(archivePath, out _);
        }

        public bool IsArchivePasswordCancelled(string archivePath)
        {
            if (string.IsNullOrWhiteSpace(archivePath))
            {
                return false;
            }

            return _archivePasswordCancelled.ContainsKey(archivePath);
        }

        private static bool IsSupportedImageExtension(string extension)
        {
            return !string.IsNullOrWhiteSpace(extension) && SupportedExtensionSet.Contains(extension);
        }

        private static bool PreferBitmapImage(string filePath)
        {
            var ext = Path.GetExtension(filePath);
            return !string.IsNullOrWhiteSpace(ext) && BitmapImageExtensionSet.Contains(ext);
        }

        private static bool PreferBitmapImageExtension(string extension)
        {
            return !string.IsNullOrWhiteSpace(extension) && BitmapImageExtensionSet.Contains(extension);
        }

        private readonly record struct DecodeTarget(int? MaxWidth, int BoxWidth, int BoxHeight)
        {
            public bool IsBox => BoxWidth > 0 && BoxHeight > 0;

            public static DecodeTarget Width(int? maxWidth) => new(maxWidth, 0, 0);

            public string CacheKeyFor(string baseKey) =>
                IsBox ? $"{baseKey}_fit{BoxWidth}x{BoxHeight}"
                : MaxWidth.HasValue ? $"{baseKey}_{MaxWidth}"
                : baseKey;
        }

        private sealed record OriginalPixelSize(int Width, int Height);

        private static readonly ConditionalWeakTable<BitmapSource, OriginalPixelSize> ReducedDecodeSizes = new();

        private sealed record StartupPrefetch(string CacheKey, Task<BitmapSource?> Task);
        private static StartupPrefetch? _startupPrefetch;

        public static void StartStartupPrefetch(string filePath, int boxWidth, int boxHeight)
        {
            if (!PreferBitmapImage(filePath))
            {
                return;
            }

            var target = new DecodeTarget(null, boxWidth, boxHeight);
            var task = Task.Run<BitmapSource?>(() =>
            {
                try
                {
                    return LoadWithBitmapImage(filePath, target);
                }
                catch
                {
                    return null;
                }
            });
            _startupPrefetch = new StartupPrefetch(target.CacheKeyFor(filePath), task);
        }

        private static Task<BitmapSource?>? TakeStartupPrefetch(string cacheKey)
        {
            var prefetch = _startupPrefetch;
            if (prefetch == null || !string.Equals(prefetch.CacheKey, cacheKey, StringComparison.Ordinal))
            {
                return null;
            }

            return Interlocked.CompareExchange(ref _startupPrefetch, null, prefetch) == prefetch
                ? prefetch.Task
                : null;
        }

        public static bool IsReducedDecode(BitmapSource? bitmap)
        {
            return bitmap != null && ReducedDecodeSizes.TryGetValue(bitmap, out _);
        }

        public static (int Width, int Height) GetOriginalPixelSize(BitmapSource bitmap)
        {
            return ReducedDecodeSizes.TryGetValue(bitmap, out var size)
                ? (size.Width, size.Height)
                : (bitmap.PixelWidth, bitmap.PixelHeight);
        }

        private static BitmapSource? LoadWithBitmapImage(string filePath, DecodeTarget target)
        {
            if (!target.IsBox)
            {
                return LoadWithBitmapImage(filePath, target.MaxWidth);
            }

            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return LoadWithBitmapImageFit(stream, target);
        }

        private static BitmapSource? LoadWithBitmapImage(byte[] data, DecodeTarget target)
        {
            if (!target.IsBox)
            {
                return LoadWithBitmapImage(data, target.MaxWidth);
            }

            using var stream = new MemoryStream(data, writable: false);
            return LoadWithBitmapImageFit(stream, target);
        }

        private static BitmapSource? LoadWithBitmapImageFit(Stream stream, DecodeTarget target)
        {
            var decoder = BitmapDecoder.Create(
                stream,
                BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.None);
            var frame = decoder.Frames[0];
            int originalWidth = frame.PixelWidth;
            int originalHeight = frame.PixelHeight;
            double originalDpiX = frame.DpiX;
            double originalDpiY = frame.DpiY;

            int? decodeWidth = null;
            if (originalWidth > 0 && originalHeight > 0)
            {
                var scale = Math.Min(
                    (double)target.BoxWidth / originalWidth,
                    (double)target.BoxHeight / originalHeight);
                if (scale < 0.9)
                {
                    decodeWidth = Math.Max(1, (int)Math.Round(originalWidth * scale));
                }
            }

            stream.Position = 0;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.StreamSource = stream;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (decodeWidth.HasValue)
            {
                bitmap.DecodePixelWidth = decodeWidth.Value;
            }
            bitmap.EndInit();
            bitmap.Freeze();

            if (!decodeWidth.HasValue || bitmap.PixelWidth >= originalWidth)
            {
                return NormalizeDpi(bitmap);
            }

            var result = StampOriginalDipSize(bitmap, originalWidth, originalHeight, originalDpiX, originalDpiY);
            ReducedDecodeSizes.AddOrUpdate(result, new OriginalPixelSize(originalWidth, originalHeight));
            return result;
        }

        private static BitmapSource StampOriginalDipSize(
            BitmapSource reduced,
            int originalWidth,
            int originalHeight,
            double originalDpiX,
            double originalDpiY)
        {
            static double Normalize(double dpi) => dpi >= 10 && dpi <= 1000 ? dpi : 96;

            var dipWidth = originalWidth * 96.0 / Normalize(originalDpiX);
            var dipHeight = originalHeight * 96.0 / Normalize(originalDpiY);
            var dpiX = reduced.PixelWidth * 96.0 / dipWidth;
            var dpiY = reduced.PixelHeight * 96.0 / dipHeight;

            if (Math.Abs(reduced.DpiX - dpiX) < 0.01 && Math.Abs(reduced.DpiY - dpiY) < 0.01)
            {
                return reduced;
            }

            BitmapSource source = reduced;
            if (source.Palette != null || source.Format.BitsPerPixel % 8 != 0)
            {
                var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
                converted.Freeze();
                source = converted;
            }

            var stride = (source.PixelWidth * source.Format.BitsPerPixel + 7) / 8;
            var pixels = new byte[stride * source.PixelHeight];
            source.CopyPixels(pixels, stride, 0);

            var result = BitmapSource.Create(
                source.PixelWidth,
                source.PixelHeight,
                dpiX,
                dpiY,
                source.Format,
                null,
                pixels,
                stride);
            result.Freeze();
            return result;
        }

        private static BitmapSource? LoadWithBitmapImage(string filePath, int? decodePixelWidth = null)
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = new Uri(filePath);
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;

            if (decodePixelWidth.HasValue)
            {
                bitmap.DecodePixelWidth = decodePixelWidth.Value;
            }

            bitmap.EndInit();
            bitmap.Freeze();
            return NormalizeDpi(bitmap);
        }

        private static BitmapSource? LoadWithMagickNet(string filePath, int? decodePixelWidth = null)
        {
            using var image = new MagickImage(filePath);
            image.AutoOrient();

            if (decodePixelWidth.HasValue && decodePixelWidth.Value > 0)
            {
                image.Resize((uint)decodePixelWidth.Value, 0);
            }

            var bitmapSource = image.ToBitmapSource();
            bitmapSource.Freeze();
            return NormalizeDpi(bitmapSource);
        }

        private static BitmapSource? LoadWithBitmapImage(byte[] data, int? decodePixelWidth = null)
        {
            using var stream = new MemoryStream(data, writable: false);

            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.StreamSource = stream;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;

            if (decodePixelWidth.HasValue)
            {
                bitmap.DecodePixelWidth = decodePixelWidth.Value;
            }

            bitmap.EndInit();
            bitmap.Freeze();
            return NormalizeDpi(bitmap);
        }

        private static BitmapSource? LoadWithMagickNet(byte[] data, int? decodePixelWidth = null)
        {
            using var image = new MagickImage(data);
            image.AutoOrient();

            if (decodePixelWidth.HasValue && decodePixelWidth.Value > 0)
            {
                image.Resize((uint)decodePixelWidth.Value, 0);
            }

            var bitmapSource = image.ToBitmapSource();
            bitmapSource.Freeze();
            return NormalizeDpi(bitmapSource);
        }

        private static bool PassesFileSizeFilter(long sizeBytes, ImageFilterOptions options)
        {
            if (!options.ShouldCheckFileSize)
            {
                return true;
            }

            if (options.MinFileSizeBytes > 0 && sizeBytes < options.MinFileSizeBytes)
            {
                return false;
            }

            if (options.MaxFileSizeBytes < long.MaxValue && sizeBytes > options.MaxFileSizeBytes)
            {
                return false;
            }

            return true;
        }

        private static bool PassesDimensionFilter(int width, int height, ImageFilterOptions options)
        {
            if (!options.ShouldCheckDimensions)
            {
                return true;
            }

            if (options.MinWidth > 0 && width < options.MinWidth)
            {
                return false;
            }

            if (options.MinHeight > 0 && height < options.MinHeight)
            {
                return false;
            }

            if (options.MaxWidth > 0 && width > options.MaxWidth)
            {
                return false;
            }

            if (options.MaxHeight > 0 && height > options.MaxHeight)
            {
                return false;
            }

            return true;
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Ticks, int Width, int Height)> DimensionCache =
            new(StringComparer.OrdinalIgnoreCase);
        private const int MaxDimensionCacheEntries = 200_000;

        public static bool TryReadImageDimensions(ImageInfo imageInfo, out int width, out int height)
        {
            width = 0;
            height = 0;
            if (imageInfo.SourceKind != ImageSourceKind.File || string.IsNullOrEmpty(imageInfo.FilePath))
            {
                return false;
            }

            var ticks = imageInfo.DateModified.Ticks;
            if (DimensionCache.TryGetValue(imageInfo.FilePath, out var cached) && cached.Ticks == ticks)
            {
                width = cached.Width;
                height = cached.Height;
                return width > 0 && height > 0;
            }

            var ok = TryGetImageDimensions(imageInfo.FilePath, out width, out height);
            if (DimensionCache.Count >= MaxDimensionCacheEntries)
            {
                DimensionCache.Clear();
            }

            DimensionCache[imageInfo.FilePath] = (ticks, ok ? width : 0, ok ? height : 0);
            return ok;
        }

        private static bool TryGetImageDimensions(string filePath, out int width, out int height)
        {
            width = 0;
            height = 0;

            if (PreferBitmapImage(filePath))
            {
                try
                {
                    using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                    if (decoder.Frames.Count > 0)
                    {
                        var frame = decoder.Frames[0];
                        width = frame.PixelWidth;
                        height = frame.PixelHeight;
                        if (width > 0 && height > 0)
                        {
                            return true;
                        }
                    }
                }
                catch
                {
                }
            }

            try
            {
                var info = new MagickImageInfo(filePath);
                width = (int)info.Width;
                height = (int)info.Height;
                return width > 0 && height > 0;
            }
            catch
            {
                return false;
            }
        }

        public ExifMetadata? ReadExifMetadata(ImageInfo imageInfo, CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return null;
            }

            return imageInfo.SourceKind switch
            {
                ImageSourceKind.File => TryReadExifFromFile(imageInfo.FilePath),
                ImageSourceKind.ZipEntry => TryReadExifFromArchive(imageInfo),
                _ => null
            };
        }

        private ExifMetadata? TryReadExifFromFile(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return null;
            }

            try
            {
                using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                return TryReadExifFromStream(stream);
            }
            catch
            {
                return null;
            }
        }

        private ExifMetadata? TryReadExifFromArchive(ImageInfo imageInfo)
        {
            if (string.IsNullOrWhiteSpace(imageInfo.ArchivePath) || string.IsNullOrWhiteSpace(imageInfo.ArchiveEntryPath))
            {
                return null;
            }

            try
            {
                var data = LoadArchiveEntryBytes(imageInfo.ArchivePath, imageInfo.ArchiveEntryPath);
                if (data == null || data.Length == 0)
                {
                    return null;
                }

                using var stream = new MemoryStream(data, writable: false);
                return TryReadExifFromStream(stream);
            }
            catch
            {
                return null;
            }
        }

        private static ExifMetadata? TryReadExifFromStream(Stream stream)
        {
            try
            {
                if (stream.CanSeek)
                {
                    stream.Position = 0;
                }

                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                if (decoder.Frames.Count == 0)
                {
                    return null;
                }

                if (decoder.Frames[0].Metadata is not BitmapMetadata metadata)
                {
                    return null;
                }

                return ExtractExif(metadata);
            }
            catch
            {
                return null;
            }
        }

        private static ExifMetadata? ExtractExif(BitmapMetadata metadata)
        {
            var dateTaken = FormatDateTaken(metadata);
            var cameraModel = FormatCameraModel(metadata);
            var aperture = FormatAperture(metadata);
            var shutterSpeed = FormatShutterSpeed(metadata);
            var iso = FormatIso(metadata);
            var focalLength = FormatFocalLength(metadata);
            var gpsLocation = FormatGpsLocation(metadata, out var gpsLatitude, out var gpsLongitude);

            if (dateTaken == null &&
                cameraModel == null &&
                aperture == null &&
                shutterSpeed == null &&
                iso == null &&
                focalLength == null &&
                gpsLocation == null)
            {
                return null;
            }

            return new ExifMetadata(
                dateTaken,
                cameraModel,
                aperture,
                shutterSpeed,
                iso,
                focalLength,
                gpsLocation,
                gpsLatitude,
                gpsLongitude);
        }

        private static string? FormatDateTaken(BitmapMetadata metadata)
        {
            var raw = NormalizeString(metadata.DateTaken)
                      ?? GetMetadataString(metadata, "/app1/ifd/exif/{ushort=36867}")
                      ?? GetMetadataString(metadata, "/app1/ifd/exif/{ushort=36868}")
                      ?? GetMetadataString(metadata, "/app1/ifd/{ushort=306}");

            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            var formats = new[]
            {
                "yyyy:MM:dd HH:mm:ss",
                "yyyy:MM:dd HH:mm:ssK",
                "yyyy-MM-dd HH:mm:ss",
                "yyyy-MM-ddTHH:mm:ss",
                "yyyy:MM:dd HH:mm:ss.fff"
            };

            if (DateTime.TryParseExact(raw, formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsed))
            {
                return parsed.ToString("yyyy-MM-dd HH:mm");
            }

            if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out parsed))
            {
                return parsed.ToString("yyyy-MM-dd HH:mm");
            }

            return raw;
        }

        private static string? FormatCameraModel(BitmapMetadata metadata)
        {
            var make = NormalizeString(metadata.CameraManufacturer)
                       ?? GetMetadataString(metadata, "/app1/ifd/{ushort=271}");
            var model = NormalizeString(metadata.CameraModel)
                        ?? GetMetadataString(metadata, "/app1/ifd/{ushort=272}");

            make = NormalizeString(make);
            model = NormalizeString(model);

            if (string.IsNullOrEmpty(make) && string.IsNullOrEmpty(model))
            {
                return null;
            }

            if (string.IsNullOrEmpty(make))
            {
                return model;
            }

            if (string.IsNullOrEmpty(model))
            {
                return make;
            }

            if (model.Contains(make, StringComparison.OrdinalIgnoreCase))
            {
                return model;
            }

            return $"{make} {model}";
        }

        private static string? FormatAperture(BitmapMetadata metadata)
        {
            var fNumber = GetMetadataRational(metadata, "/app1/ifd/exif/{ushort=33437}");
            if (!fNumber.HasValue)
            {
                var apertureValue = GetMetadataRational(metadata, "/app1/ifd/exif/{ushort=37378}");
                if (apertureValue.HasValue && apertureValue.Value > 0)
                {
                    fNumber = Math.Pow(2, apertureValue.Value / 2.0);
                }
            }

            if (!fNumber.HasValue || fNumber.Value <= 0)
            {
                return null;
            }

            return $"f/{fNumber.Value:0.0#}";
        }

        private static string? FormatShutterSpeed(BitmapMetadata metadata)
        {
            var exposureSeconds = GetMetadataRational(metadata, "/app1/ifd/exif/{ushort=33434}");
            if (!exposureSeconds.HasValue)
            {
                var shutterSpeedValue = GetMetadataRational(metadata, "/app1/ifd/exif/{ushort=37377}");
                if (shutterSpeedValue.HasValue)
                {
                    exposureSeconds = Math.Pow(2, -shutterSpeedValue.Value);
                }
            }

            return FormatExposureTime(exposureSeconds);
        }

        private static string? FormatIso(BitmapMetadata metadata)
        {
            var iso = GetMetadataInt(metadata, "/app1/ifd/exif/{ushort=34855}");
            if (!iso.HasValue || iso.Value <= 0)
            {
                return null;
            }

            return iso.Value.ToString(CultureInfo.InvariantCulture);
        }

        private static string? FormatFocalLength(BitmapMetadata metadata)
        {
            var focalLength = GetMetadataRational(metadata, "/app1/ifd/exif/{ushort=37386}");
            if (!focalLength.HasValue || focalLength.Value <= 0)
            {
                return null;
            }

            return $"{focalLength.Value:0.#} mm";
        }

        private static string? FormatGpsLocation(BitmapMetadata metadata, out double? latitude, out double? longitude)
        {
            latitude = null;
            longitude = null;

            var latitudeRef = GetMetadataString(metadata, "/app1/ifd/gps/{ushort=1}");
            var latitudeValue = ConvertGpsCoordinate(SafeGetMetadataQuery(metadata, "/app1/ifd/gps/{ushort=2}"));
            var longitudeRef = GetMetadataString(metadata, "/app1/ifd/gps/{ushort=3}");
            var longitudeValue = ConvertGpsCoordinate(SafeGetMetadataQuery(metadata, "/app1/ifd/gps/{ushort=4}"));

            if (!latitudeValue.HasValue || !longitudeValue.HasValue)
            {
                return null;
            }

            var latValue = ApplyGpsRef(latitudeValue.Value, latitudeRef);
            var lonValue = ApplyGpsRef(longitudeValue.Value, longitudeRef);

            latitude = latValue;
            longitude = lonValue;

            var latLabel = GetGpsRef(latitudeRef, latValue, 'N', 'S');
            var lonLabel = GetGpsRef(longitudeRef, lonValue, 'E', 'W');

            return FormatGpsDms(latLabel, latValue, lonLabel, lonValue);
        }

        private static string? GetMetadataString(BitmapMetadata metadata, string query)
        {
            var value = SafeGetMetadataQuery(metadata, query);
            return NormalizeMetadataString(value);
        }

        private static string? NormalizeMetadataString(object? value)
        {
            switch (value)
            {
                case null:
                    return null;
                case string s:
                    return NormalizeString(s);
                case byte[] bytes:
                    return NormalizeString(Encoding.ASCII.GetString(bytes));
                case ushort[] ushorts:
                    return NormalizeString(new string(ushorts.Select(u => (char)u).ToArray()));
                case char[] chars:
                    return NormalizeString(new string(chars));
                default:
                    return null;
            }
        }

        private static int? GetMetadataInt(BitmapMetadata metadata, string query)
        {
            var value = SafeGetMetadataQuery(metadata, query);
            return value switch
            {
                byte b => b,
                sbyte sb => sb,
                short s => s,
                ushort us => us,
                int i => i,
                uint ui => ui <= int.MaxValue ? (int)ui : null,
                long l => l is <= int.MaxValue and >= int.MinValue ? (int)l : null,
                ulong ul => ul <= int.MaxValue ? (int)ul : null,
                byte[] bytes when bytes.Length > 0 => bytes[0],
                ushort[] ushorts when ushorts.Length > 0 => ushorts[0],
                uint[] uints when uints.Length > 0 => uints[0] <= int.MaxValue ? (int)uints[0] : null,
                int[] ints when ints.Length > 0 => ints[0],
                _ => null
            };
        }

        private static double? GetMetadataRational(BitmapMetadata metadata, string query)
        {
            var value = SafeGetMetadataQuery(metadata, query);
            return DecodeRationalValue(value);
        }

        private static string? FormatExposureTime(double? seconds)
        {
            if (!seconds.HasValue || seconds.Value <= 0)
            {
                return null;
            }

            var value = seconds.Value;
            if (value >= 1)
            {
                return $"{value:0.###} s";
            }

            var denominator = (int)Math.Round(1.0 / value);
            if (denominator > 0)
            {
                var approx = 1.0 / denominator;
                if (Math.Abs(approx - value) / value <= 0.02)
                {
                    return $"1/{denominator} s";
                }
            }

            return $"{value:0.###} s";
        }

        private static double? DecodeRationalValue(object? value)
        {
            return value switch
            {
                null => null,
                double d => d,
                float f => f,
                int i => i,
                uint ui => ui,
                long l => DecodeSignedRational(l),
                ulong ul => DecodeUnsignedRational(ul),
                short s => s,
                ushort us => us,
                string s => ParseRationalString(s),
                uint[] uiArr when uiArr.Length >= 2 => uiArr[1] == 0 ? null : (double)uiArr[0] / uiArr[1],
                ushort[] usArr when usArr.Length >= 2 => usArr[1] == 0 ? null : (double)usArr[0] / usArr[1],
                _ => null
            };
        }

        private static double[]? DecodeRationalArray(object? value)
        {
            switch (value)
            {
                case ulong[] ulArr when ulArr.Length > 0:
                    return ulArr.Select(DecodeUnsignedRational)
                        .Where(v => v.HasValue)
                        .Select(v => v!.Value)
                        .ToArray();
                case long[] lArr when lArr.Length > 0:
                    return lArr.Select(DecodeSignedRational)
                        .Where(v => v.HasValue)
                        .Select(v => v!.Value)
                        .ToArray();
                case uint[] uiArr when uiArr.Length > 0:
                    if (uiArr.Length % 2 == 0)
                    {
                        var list = new List<double>(uiArr.Length / 2);
                        for (var i = 0; i < uiArr.Length; i += 2)
                        {
                            if (uiArr[i + 1] == 0)
                            {
                                return null;
                            }
                            list.Add((double)uiArr[i] / uiArr[i + 1]);
                        }
                        return list.ToArray();
                    }
                    return uiArr.Select(v => (double)v).ToArray();
                case ushort[] usArr when usArr.Length > 0:
                    if (usArr.Length % 2 == 0)
                    {
                        var list = new List<double>(usArr.Length / 2);
                        for (var i = 0; i < usArr.Length; i += 2)
                        {
                            if (usArr[i + 1] == 0)
                            {
                                return null;
                            }
                            list.Add((double)usArr[i] / usArr[i + 1]);
                        }
                        return list.ToArray();
                    }
                    return usArr.Select(v => (double)v).ToArray();
                default:
                    return null;
            }
        }

        private static double? ConvertGpsCoordinate(object? value)
        {
            var parts = DecodeRationalArray(value);

            if (parts == null || parts.Length < 3)
            {

                return null;
            }
            double result = parts[0] + (parts[1] / 60.0) + (parts[2] / 3600.0);

            return result;
        }

        private static double ApplyGpsRef(double coordinate, string? reference)
        {
            if (string.IsNullOrWhiteSpace(reference))
            {
                return coordinate;
            }

            var refValue = reference.Trim().ToUpperInvariant();
            if (refValue == "S" || refValue == "W")
            {
                return -Math.Abs(coordinate);
            }

            return Math.Abs(coordinate);
        }

        private static char GetGpsRef(string? reference, double coordinate, char positive, char negative)
        {
            if (!string.IsNullOrWhiteSpace(reference))
            {
                var upper = reference.Trim().ToUpperInvariant();
                if (upper.Length > 0)
                {
                    if (upper[0] == negative)
                    {
                        return negative;
                    }

                    if (upper[0] == positive)
                    {
                        return positive;
                    }
                }
            }

            return coordinate < 0 ? negative : positive;
        }

        private static string FormatGpsDms(char latRef, double latValue, char lonRef, double lonValue)
        {
            ToDms(latValue, out var latDeg, out var latMin, out var latSec);
            ToDms(lonValue, out var lonDeg, out var lonMin, out var lonSec);

            var latSecText = latSec.ToString("0.00", CultureInfo.InvariantCulture);
            var lonSecText = lonSec.ToString("0.00", CultureInfo.InvariantCulture);

            return $"{latRef} {latDeg}\u00B0{latMin}'{latSecText}\" ,{lonRef} {lonDeg}\u00B0{lonMin}'{lonSecText}\"";
        }

        private static void ToDms(double value, out int degrees, out int minutes, out double seconds)
        {
            var abs = Math.Abs(value);
            degrees = (int)Math.Floor(abs);
            var minutesFull = (abs - degrees) * 60.0;
            minutes = (int)Math.Floor(minutesFull);
            seconds = (minutesFull - minutes) * 60.0;

            seconds = Math.Round(seconds, 2, MidpointRounding.AwayFromZero);
            if (seconds >= 60.0)
            {
                seconds = 0.0;
                minutes += 1;
            }

            if (minutes >= 60)
            {
                minutes = 0;
                degrees += 1;
            }
        }

        private static string? NormalizeString(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            var cleaned = value.Trim().Trim('\0');
            return string.IsNullOrWhiteSpace(cleaned) ? null : cleaned;
        }

        private static object? SafeGetMetadataQuery(BitmapMetadata metadata, string query)
        {
            try
            {
                return metadata.GetQuery(query);
            }
            catch
            {
                return null;
            }
        }

        private static double? DecodeUnsignedRational(ulong value)
        {
            var numerator = (uint)(value >> 32);
            var denominator = (uint)(value & 0xFFFFFFFF);

            if (denominator == 0)
            {
                return null;
            }

            double result = (double)denominator / numerator;

            return result;
        }

        private static double? DecodeSignedRational(long value)
        {
            var numerator = (int)(value >> 32);
            var denominator = (int)(value & 0xFFFFFFFF);
            if (denominator == 0)
            {
                return null;
            }

            return numerator / (double)denominator;
        }

        private static double? ParseRationalString(string value)
        {
            var cleaned = NormalizeString(value);
            if (string.IsNullOrWhiteSpace(cleaned))
            {
                return null;
            }

            if (double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }

            var parts = cleaned.Split('/');
            if (parts.Length == 2 &&
                double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var numerator) &&
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var denominator) &&
                Math.Abs(denominator) > double.Epsilon)
            {
                return numerator / denominator;
            }

            return null;
        }

        private static ImageInfo CreateImageInfoFromFileInfo(
            string filePath,
            FileInfo fileInfo,
            bool readDimensions = false)
        {
            var imageInfo = new ImageInfo
            {
                FilePath = filePath,
                SourceKind = ImageSourceKind.File,
                FileSize = fileInfo.Exists ? fileInfo.Length : 0,
                DateModified = fileInfo.Exists ? fileInfo.LastWriteTime : DateTime.MinValue
            };

            if (readDimensions && TryGetImageDimensions(filePath, out var width, out var height))
            {
                imageInfo.Width = width;
                imageInfo.Height = height;
            }

            return imageInfo;
        }

        public bool PassesFolderFilters(string filePath, ImageFilterOptions options, out FileInfo? fileInfo)
        {
            fileInfo = null;

            if (!IsSupportedImage(filePath))
            {
                return false;
            }

            if (!options.ShouldCheckFileSize && !options.ShouldCheckDimensions)
            {
                return true;
            }

            if (options.ShouldCheckFileSize)
            {
                try
                {
                    fileInfo = new FileInfo(filePath);
                }
                catch
                {
                    return false;
                }

                if (!fileInfo.Exists || !PassesFileSizeFilter(fileInfo.Length, options))
                {
                    return false;
                }
            }

            if (options.ShouldCheckDimensions)
            {
                if (!TryGetImageDimensions(filePath, out var width, out var height))
                {
                    return false;
                }

                if (!PassesDimensionFilter(width, height, options))
                {
                    return false;
                }
            }

            return true;
        }

        private static byte[] ReadAllBytes(Stream stream, long? expectedSize = null)
        {
            if (expectedSize is > 0 and <= int.MaxValue)
            {
                using var ms = new MemoryStream((int)expectedSize.Value);
                stream.CopyTo(ms);
                return ms.ToArray();
            }

            using var result = new MemoryStream();
            stream.CopyTo(result);
            return result.ToArray();
        }

        private static byte[] ReadZipEntryBytes(string archivePath, string entryPath, long? expectedSize = null)
        {
            using var archiveStream = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var archive = new ZipArchive(archiveStream, ZipArchiveMode.Read, leaveOpen: false);

            var entry = archive.GetEntry(entryPath);
            if (entry == null)
            {
                throw new FileNotFoundException($"壓縮包中找不到條目: {entryPath}", archivePath);
            }

            using var entryStream = entry.Open();
            return ReadAllBytes(entryStream, expectedSize ?? entry.Length);
        }

        private static void ExtractZipEntryToFile(string archivePath, string entryPath, string destinationPath)
        {
            using var archiveStream = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var archive = new ZipArchive(archiveStream, ZipArchiveMode.Read, leaveOpen: false);

            var entry = archive.GetEntry(entryPath);
            if (entry == null)
            {
                throw new FileNotFoundException($"壓縮包中找不到條目: {entryPath}", archivePath);
            }

            using var entryStream = entry.Open();
            using var output = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.Read);
            entryStream.CopyTo(output);
        }

        private static bool ShouldFallbackToSharpCompress(Exception ex)
        {
            for (var current = ex; current != null; current = current.InnerException)
            {
                if (current is InvalidDataException or NotSupportedException)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool LooksLikePasswordRelatedFailure(Exception ex)
        {
            for (var current = ex; current != null; current = current.InnerException)
            {
                var message = current.Message;
                if (string.IsNullOrWhiteSpace(message))
                {
                    continue;
                }

                var lower = message.ToLowerInvariant();
                if (lower.Contains("password") ||
                    lower.Contains("encrypted") ||
                    lower.Contains("wrong password") ||
                    lower.Contains("crypt") ||
                    lower.Contains("aes"))
                {
                    return true;
                }
            }
            return false;
        }

        private string? PromptForArchivePassword(string archivePath, string? errorMessage)
        {
            var app = Application.Current;
            if (app == null)
            {
                return null;
            }

            string? ShowDialog()
            {
                var dialog = new ArchivePasswordDialog(archivePath, errorMessage)
                {
                    Owner = app.MainWindow,
                    WindowStartupLocation = app.MainWindow != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen
                };

                return dialog.ShowDialog() == true ? dialog.Password : null;
            }

            if (app.Dispatcher.CheckAccess())
            {
                return ShowDialog();
            }

            return app.Dispatcher.Invoke(ShowDialog);
        }

        private string? GetOrPromptArchivePassword(string archivePath, string? errorMessage, string? currentPassword, bool forceNewPassword)
        {
            if (_archivePasswordCancelled.ContainsKey(archivePath))
            {
                return null;
            }

            bool raiseCanceledEvent = false;
            var lockObj = _archivePasswordLocks.GetOrAdd(archivePath, _ => new object());
            string? resultPassword = null;
            lock (lockObj)
            {
                if (_archivePasswordCancelled.ContainsKey(archivePath))
                {
                    return null;
                }

                if (_archivePasswordCache.TryGetValue(archivePath, out var cached))
                {
                    if (!forceNewPassword)
                    {
                        return cached;
                    }

                    if (!string.Equals(cached, currentPassword, StringComparison.Ordinal))
                    {
                        return cached;
                    }
                }

                var password = PromptForArchivePassword(archivePath, errorMessage);
                if (password == null)
                {
                    if (_archivePasswordCancelled.TryAdd(archivePath, true))
                    {
                        raiseCanceledEvent = true;
                    }

                    _archivePasswordCache.TryRemove(archivePath, out _);
                    resultPassword = null;
                }
                else
                {
                    _archivePasswordCancelled.TryRemove(archivePath, out _);
                    _archivePasswordCache[archivePath] = password;
                    resultPassword = password;
                }

            }

            if (raiseCanceledEvent)
            {
                try
                {
                    ArchivePasswordCanceled?.Invoke(archivePath);
                }
                catch
                {
                }
            }

            return resultPassword;
        }

        private static string NormalizeArchiveEntryPath(string entryPath)
        {
            return (entryPath ?? string.Empty).Replace('\\', '/');
        }

        private byte[] ReadArchiveEntryBytes(string archivePath, string entryPath, long? expectedSize = null)
        {
            var ext = GetArchiveExtension(archivePath);
            var backend = GetArchiveBackend(archivePath);

            if (IsZipLikeArchive(ext) && backend == ArchiveBackend.ZipArchive)
            {
                try
                {
                    return ReadZipEntryBytes(archivePath, entryPath, expectedSize);
                }
                catch (Exception ex) when (ShouldFallbackToSharpCompress(ex))
                {
                    ForceSharpCompressBackend(archivePath);
                }
            }

            ForceSharpCompressBackend(archivePath);
            return ReadArchiveEntryBytesWithSharpCompress(archivePath, entryPath, expectedSize);
        }

        private void ExtractArchiveEntryToFile(string archivePath, string entryPath, string destinationPath)
        {
            var ext = GetArchiveExtension(archivePath);
            var backend = GetArchiveBackend(archivePath);

            if (IsZipLikeArchive(ext) && backend == ArchiveBackend.ZipArchive)
            {
                try
                {
                    ExtractZipEntryToFile(archivePath, entryPath, destinationPath);
                    return;
                }
                catch (Exception ex) when (ShouldFallbackToSharpCompress(ex))
                {
                    ForceSharpCompressBackend(archivePath);
                }
            }

            ForceSharpCompressBackend(archivePath);
            ExtractArchiveEntryToFileWithSharpCompress(archivePath, entryPath, destinationPath);
        }

        private static IArchive OpenSharpCompressArchive(string archivePath, string? password)
        {
            var options = new ReaderOptions
            {
                Password = password
            };

            return ArchiveFactory.OpenArchive(archivePath, options);
        }

        private static IArchiveEntry FindSharpCompressEntry(IArchive archive, string entryPath)
        {
            var normalizedTarget = NormalizeArchiveEntryPath(entryPath);

            var entry = archive.Entries.FirstOrDefault(e =>
                !e.IsDirectory &&
                !string.IsNullOrWhiteSpace(e.Key) &&
                NormalizeArchiveEntryPath(e.Key) == normalizedTarget);

            entry ??= archive.Entries.FirstOrDefault(e =>
                !e.IsDirectory &&
                !string.IsNullOrWhiteSpace(e.Key) &&
                string.Equals(NormalizeArchiveEntryPath(e.Key), normalizedTarget, StringComparison.OrdinalIgnoreCase));

            if (entry == null)
            {
                throw new FileNotFoundException($"壓縮包中找不到條目: {entryPath}");
            }

            return entry;
        }

        private byte[] ReadArchiveEntryBytesWithSharpCompress(string archivePath, string entryPath, long? expectedSize)
        {
            if (_archivePasswordCancelled.ContainsKey(archivePath))
            {
                throw new OperationCanceledException("已取消輸入密碼。");
            }

            var ext = GetArchiveExtension(archivePath);
            var isRar = IsRarLikeArchive(ext);

            _archivePasswordCache.TryGetValue(archivePath, out var password);

            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    using var archive = OpenSharpCompressArchive(archivePath, password);
                    var entry = FindSharpCompressEntry(archive, entryPath);
                    using var entryStream = entry.OpenEntryStream();
                    return ReadAllBytes(entryStream, expectedSize);
                }
                catch (Exception ex) when ((password == null && isRar) || LooksLikePasswordRelatedFailure(ex))
                {
                    var message = password == null ? "請輸入壓縮包密碼：" : "密碼錯誤或無法解密，請重試：";
                    var newPassword = GetOrPromptArchivePassword(archivePath, message, password, forceNewPassword: password != null);
                    if (newPassword == null)
                    {
                        throw new OperationCanceledException("已取消輸入密碼。", ex);
                    }

                    password = newPassword;
                }
            }

            throw new InvalidOperationException("無法解密壓縮包內容：已多次嘗試密碼仍失敗。");
        }

        private void ExtractArchiveEntryToFileWithSharpCompress(string archivePath, string entryPath, string destinationPath)
        {
            if (_archivePasswordCancelled.ContainsKey(archivePath))
            {
                throw new OperationCanceledException("已取消輸入密碼。");
            }

            var ext = GetArchiveExtension(archivePath);
            var isRar = IsRarLikeArchive(ext);

            _archivePasswordCache.TryGetValue(archivePath, out var password);

            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    using var archive = OpenSharpCompressArchive(archivePath, password);
                    var entry = FindSharpCompressEntry(archive, entryPath);
                    using var entryStream = entry.OpenEntryStream();
                    using var output = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.Read);
                    entryStream.CopyTo(output);
                    return;
                }
                catch (Exception ex) when ((password == null && isRar) || LooksLikePasswordRelatedFailure(ex))
                {
                    var message = password == null ? "請輸入壓縮包密碼：" : "密碼錯誤或無法解密，請重試：";
                    var newPassword = GetOrPromptArchivePassword(archivePath, message, password, forceNewPassword: password != null);
                    if (newPassword == null)
                    {
                        throw new OperationCanceledException("已取消輸入密碼。", ex);
                    }

                    password = newPassword;
                }
            }

            throw new InvalidOperationException("無法解密壓縮包內容：已多次嘗試密碼仍失敗。");
        }

        private static string StableHash(string value)
        {
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
            return Convert.ToHexString(bytes.AsSpan(0, 16));
        }

        private static string GetArchiveId(string archivePath)
        {
            var info = new FileInfo(archivePath);
            var len = info.Exists ? info.Length : 0;
            var ticks = info.Exists ? info.LastWriteTimeUtc.Ticks : 0;
            return StableHash($"{archivePath}|{len}|{ticks}");
        }

        private string GetExtractedEntryPath(string archivePath, string entryPath, string extension)
        {
            var archiveId = GetArchiveId(archivePath);
            var entryId = StableHash(entryPath);
            var ext = extension ?? string.Empty;
            return Path.Combine(_archiveExtractSessionRoot, archiveId, $"{entryId}{ext}");
        }

        private string EnsureZipEntryExtractedToTemp(ImageInfo imageInfo)
        {
            var archivePath = imageInfo.ArchivePath;
            var entryPath = imageInfo.ArchiveEntryPath;
            if (string.IsNullOrWhiteSpace(archivePath) || string.IsNullOrWhiteSpace(entryPath))
            {
                throw new InvalidOperationException("壓縮包圖片缺少 ArchivePath/ArchiveEntryPath 資訊。");
            }

            var cacheKey = imageInfo.CacheKey;
            var expectedSize = imageInfo.FileSize;
            var lockObj = _archiveExtractLocks.GetOrAdd(cacheKey, _ => new object());

            lock (lockObj)
            {
                var extractedPath = GetExtractedEntryPath(archivePath, entryPath, imageInfo.FileExtension);

                if (File.Exists(extractedPath))
                {
                    try
                    {
                        if (expectedSize <= 0 || new FileInfo(extractedPath).Length == expectedSize)
                        {
                            TouchExtractCache(cacheKey, extractedPath, expectedSize);
                            return extractedPath;
                        }
                    }
                    catch
                    {
                    }
                }

                var parent = Path.GetDirectoryName(extractedPath);
                if (!string.IsNullOrWhiteSpace(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                var tempPath = $"{extractedPath}.{Guid.NewGuid():N}.tmp";
                try
                {
                    ExtractArchiveEntryToFile(archivePath, entryPath, tempPath);
                    File.Move(tempPath, extractedPath, overwrite: true);
                }
                finally
                {
                    try
                    {
                        if (File.Exists(tempPath))
                        {
                            File.Delete(tempPath);
                        }
                    }
                    catch
                    {
                    }
                }

                var actualSize = expectedSize;
                try
                {
                    if (actualSize <= 0 && File.Exists(extractedPath))
                    {
                        actualSize = new FileInfo(extractedPath).Length;
                    }
                }
                catch
                {
                }

                TouchExtractCache(cacheKey, extractedPath, actualSize);

                EvictExtractCacheIfNeeded();
                return extractedPath;
            }
        }

        private void TouchExtractCache(string cacheKey, string filePath, long sizeBytes)
        {
            lock (_archiveExtractCacheLock)
            {
                if (_archiveExtractIndex.TryGetValue(cacheKey, out var existing))
                {
                    _archiveExtractTotalBytes -= existing.Value.SizeBytes;
                    existing.Value = new ExtractCacheItem(cacheKey, filePath, sizeBytes);
                    _archiveExtractTotalBytes += sizeBytes;

                    _archiveExtractLru.Remove(existing);
                    _archiveExtractLru.AddFirst(existing);

                    return;
                }

                var node = new LinkedListNode<ExtractCacheItem>(new ExtractCacheItem(cacheKey, filePath, sizeBytes));
                _archiveExtractLru.AddFirst(node);
                _archiveExtractIndex.Add(cacheKey, node);
                _archiveExtractTotalBytes += sizeBytes;
            }
        }

        private void EvictExtractCacheIfNeeded()
        {
            lock (_archiveExtractCacheLock)
            {
                while (_archiveExtractIndex.Count > DefaultMaxExtractCacheFiles || _archiveExtractTotalBytes > DefaultMaxExtractCacheBytes)
                {
                    var node = _archiveExtractLru.Last;
                    if (node == null)
                    {
                        break;
                    }

                    var item = node.Value;

                    try
                    {
                        File.Delete(item.FilePath);
                    }
                    catch (IOException)
                    {
                        break;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        break;
                    }

                    _archiveExtractLru.RemoveLast();
                    _archiveExtractIndex.Remove(item.CacheKey);
                    _archiveExtractTotalBytes -= item.SizeBytes;
                }
            }
        }
        private void ClearExtractCache()
        {
            lock (_archiveExtractCacheLock)
            {
                foreach (var item in _archiveExtractLru)
                {
                    try
                    {
                        File.Delete(item.FilePath);
                    }
                    catch
                    {
                    }
                }

                _archiveExtractLru.Clear();
                _archiveExtractIndex.Clear();
                _archiveExtractTotalBytes = 0;
            }

            _archiveExtractLocks.Clear();

            try
            {
                if (Directory.Exists(_archiveExtractSessionRoot))
                {
                    Directory.Delete(_archiveExtractSessionRoot, recursive: true);
                }
            }
            catch
            {
            }
        }

        private BitmapSource? LoadBitmap(
            ImageInfo imageInfo,
            int? decodePixelWidth,
            PdfRenderPriority pdfPriority = PdfRenderPriority.Normal,
            CancellationToken cancellationToken = default)
        {
            return LoadBitmap(imageInfo, DecodeTarget.Width(decodePixelWidth));
        }

        private BitmapSource? LoadBitmap(ImageInfo imageInfo, DecodeTarget target)
        {
            int? decodePixelWidth = target.MaxWidth;

            if (imageInfo.SourceKind == ImageSourceKind.PdfPage)
            {
                throw new InvalidOperationException("PDF 頁面必須通過非同步載入路徑渲染。");
            }

            if (imageInfo.SourceKind == ImageSourceKind.ZipEntry)
            {
                return ArchiveLoadStrategy switch
                {
                    ArchiveLoadStrategy.Stream => LoadBitmapFromZipEntryStream(imageInfo, target),
                    ArchiveLoadStrategy.TempExtractLru => LoadBitmapFromZipEntryTempExtractLru(imageInfo, target),
                    _ => LoadBitmapFromZipEntryStream(imageInfo, target)
                };
            }

            var filePath = imageInfo.FilePath;

            if (PreferBitmapImage(filePath))
            {
                try
                {
                    return LoadWithBitmapImage(filePath, target);
                }
                catch (Exception bitmapEx)
                {
                    try
                    {
                        return LoadWithMagickNet(filePath, decodePixelWidth);
                    }
                    catch (Exception magickEx)
                    {
                        throw new InvalidOperationException(
                            $"BitmapImage 解碼失敗: {bitmapEx.Message}; Magick.NET 解碼失敗: {magickEx.Message}",
                            magickEx);
                    }
                }
            }

            return LoadWithMagickNet(filePath, decodePixelWidth);
        }

        private BitmapSource? LoadBitmapFromZipEntryStream(ImageInfo imageInfo, DecodeTarget target)
        {
            var decodePixelWidth = target.MaxWidth;
            var archivePath = imageInfo.ArchivePath;
            var entryPath = imageInfo.ArchiveEntryPath;
            if (string.IsNullOrWhiteSpace(archivePath) || string.IsNullOrWhiteSpace(entryPath))
            {
                throw new InvalidOperationException("壓縮包圖片缺少 ArchivePath/ArchiveEntryPath 資訊。");
            }

            var bytes = ReadArchiveEntryBytes(archivePath, entryPath, imageInfo.FileSize);

            BitmapSource? bitmap;
            if (PreferBitmapImageExtension(imageInfo.FileExtension))
            {
                try
                {
                    bitmap = LoadWithBitmapImage(bytes, target);
                }
                catch (Exception bitmapEx)
                {
                    try
                    {
                        bitmap = LoadWithMagickNet(bytes, decodePixelWidth);
                    }
                    catch (Exception magickEx)
                    {
                        throw new InvalidOperationException(
                            $"BitmapImage 解碼失敗: {bitmapEx.Message}; Magick.NET 解碼失敗: {magickEx.Message}",
                            magickEx);
                    }
                }
            }
            else
            {
                bitmap = LoadWithMagickNet(bytes, decodePixelWidth);
            }

            return bitmap;
        }

        private BitmapSource? LoadBitmapFromZipEntryTempExtractLru(ImageInfo imageInfo, DecodeTarget target)
        {
            var decodePixelWidth = target.MaxWidth;
            var extractedPath = EnsureZipEntryExtractedToTemp(imageInfo);

            if (PreferBitmapImage(extractedPath))
            {
                try
                {
                    return LoadWithBitmapImage(extractedPath, target);
                }
                catch (Exception bitmapEx)
                {
                    try
                    {
                        return LoadWithMagickNet(extractedPath, decodePixelWidth);
                    }
                    catch (Exception magickEx)
                    {
                        throw new InvalidOperationException(
                            $"BitmapImage 解碼失敗: {bitmapEx.Message}; Magick.NET 解碼失敗: {magickEx.Message}",
                            magickEx);
                    }
                }
            }

            return LoadWithMagickNet(extractedPath, decodePixelWidth);
        }

        public IEnumerable<ImageInfo> ScanFolder(string folderPath)
        {
            return ScanFolder(folderPath, includeSubfolders: false, maxSubfolderDepth: 0, filterOptions: null);
        }

        public IEnumerable<ImageInfo> ScanFolder(string folderPath, bool includeSubfolders, int maxSubfolderDepth, ImageFilterOptions? filterOptions = null)
        {
            if (!Directory.Exists(folderPath))
                yield break;

            IEnumerable<string> files;
            try
            {
                files = EnumerateFilesForScan(folderPath, includeSubfolders, maxSubfolderDepth);
            }
            catch
            {
                yield break;
            }

            var comparer = new NaturalStringComparer();
            var shouldApplyFilters = filterOptions != null &&
                                     (filterOptions.ShouldCheckFileSize || filterOptions.ShouldCheckDimensions);
            foreach (var item in files
                         .Where(IsSupportedImage)
                         .Select(file => new { File = file, SortKey = GetRelativeSortKey(folderPath, file) })
                         .OrderBy(x => x.SortKey, comparer)
                         .ThenBy(x => x.File, StringComparer.OrdinalIgnoreCase))
            {
                FileInfo? fileInfo = null;
                if (shouldApplyFilters && filterOptions != null && !PassesFolderFilters(item.File, filterOptions, out fileInfo))
                {
                    continue;
                }

                fileInfo ??= new FileInfo(item.File);
                var info = CreateImageInfoFromFileInfo(
                    item.File,
                    fileInfo,
                    readDimensions: filterOptions?.ShouldCheckDimensions == true);
                info.RelativePath = item.SortKey;
                yield return info;
            }
        }

        private static IEnumerable<string> EnumerateFilesForScan(string folderPath, bool includeSubfolders, int maxSubfolderDepth)
        {
            var baseOptions = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };

            if (!includeSubfolders || maxSubfolderDepth == 0)
            {
                return Directory.EnumerateFiles(folderPath, "*", baseOptions);
            }

            if (maxSubfolderDepth < 0)
            {
                var recursiveOptions = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint
                };

                return Directory.EnumerateFiles(folderPath, "*", recursiveOptions);
            }

            return EnumerateFilesWithDepthLimit(folderPath, maxSubfolderDepth, baseOptions);
        }

        private static IEnumerable<string> EnumerateFilesWithDepthLimit(string rootFolder, int maxSubfolderDepth, EnumerationOptions options)
        {
            var pending = new Stack<(string Folder, int Depth)>();
            pending.Push((rootFolder, 0));

            while (pending.Count > 0)
            {
                var (folder, depth) = pending.Pop();

                IEnumerable<string> files;
                try
                {
                    files = Directory.EnumerateFiles(folder, "*", options);
                }
                catch
                {
                    continue;
                }

                foreach (var file in files)
                {
                    yield return file;
                }

                if (depth >= maxSubfolderDepth)
                {
                    continue;
                }

                IEnumerable<string> subFolders;
                try
                {
                    subFolders = Directory.EnumerateDirectories(folder, "*", options);
                }
                catch
                {
                    continue;
                }

                foreach (var subFolder in subFolders)
                {
                    pending.Push((subFolder, depth + 1));
                }
            }
        }

        private static string GetRelativeSortKey(string rootFolder, string filePath)
        {
            try
            {
                var relative = Path.GetRelativePath(rootFolder, filePath);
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

        public IEnumerable<ImageInfo> ScanArchive(string archivePath)
        {
            if (!File.Exists(archivePath) || !IsSupportedArchive(archivePath))
            {
                return Array.Empty<ImageInfo>();
            }

            var ext = GetArchiveExtension(archivePath);
            var backend = GetArchiveBackend(archivePath);

            if (IsRarLikeArchive(ext) || backend == ArchiveBackend.SharpCompress)
            {
                return ScanArchiveWithSharpCompress(archivePath);
            }

            try
            {
                return ScanArchiveWithZipArchive(archivePath);
            }
            catch (Exception ex) when (ShouldFallbackToSharpCompress(ex))
            {
                ForceSharpCompressBackend(archivePath);
                return ScanArchiveWithSharpCompress(archivePath);
            }
        }

        private static IReadOnlyList<ImageInfo> ScanArchiveWithZipArchive(string archivePath)
        {
            using var stream = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);

            var entries = archive.Entries
                .Where(e => !string.IsNullOrWhiteSpace(e.Name))
                .Where(e => IsSupportedImageExtension(Path.GetExtension(e.FullName)))
                .OrderBy(e => e.FullName, new NaturalStringComparer())
                .ToList();

            var result = new List<ImageInfo>(entries.Count);
            foreach (var entry in entries)
            {
                var modified = entry.LastWriteTime.LocalDateTime;
                result.Add(ImageInfo.FromZipEntry(archivePath, entry.FullName, entry.Length, modified));
            }

            return result;
        }

        private IReadOnlyList<ImageInfo> ScanArchiveWithSharpCompress(string archivePath)
        {
            ForceSharpCompressBackend(archivePath);

            if (_archivePasswordCancelled.ContainsKey(archivePath))
            {
                throw new OperationCanceledException("已取消輸入密碼。");
            }

            var ext = GetArchiveExtension(archivePath);
            var isRar = IsRarLikeArchive(ext);

            _archivePasswordCache.TryGetValue(archivePath, out var password);

            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    using var archive = OpenSharpCompressArchive(archivePath, password);

                    var entries = archive.Entries
                        .Where(e => !e.IsDirectory)
                        .Where(e => !string.IsNullOrWhiteSpace(e.Key))
                        .Where(e => IsSupportedImageExtension(Path.GetExtension(e.Key)))
                        .OrderBy(e => e.Key, new NaturalStringComparer())
                        .ToList();

                    var result = new List<ImageInfo>(entries.Count);
                    foreach (var entry in entries)
                    {
                        var modified = entry.LastModifiedTime?.ToLocalTime() ?? DateTime.MinValue;
                        result.Add(ImageInfo.FromZipEntry(archivePath, entry.Key, entry.Size, modified));
                    }

                    return result;
                }
                catch (Exception ex)
                {
                    var hasPassword = !string.IsNullOrEmpty(password);
                    var shouldPrompt = !hasPassword ? (isRar || LooksLikePasswordRelatedFailure(ex)) : LooksLikePasswordRelatedFailure(ex);
                    if (!shouldPrompt || attempt >= 2)
                    {
                        throw;
                    }

                    var message = hasPassword ? "密碼錯誤或無法解密，請重試：" : "請輸入壓縮包密碼：";
                    var newPassword = GetOrPromptArchivePassword(archivePath, message, password, forceNewPassword: hasPassword);
                    if (newPassword == null)
                    {
                        throw new OperationCanceledException("已取消輸入密碼。", ex);
                    }

                    password = newPassword;
                }
            }

            return Array.Empty<ImageInfo>();
        }

        private bool TryGetAndTouchThumbnail(string cacheKey, out BitmapSource? value)
        {
            return _thumbnailCache.TryGetValue(cacheKey, out value);
        }

        public Task<BitmapSource?> LoadThumbnailAsync(
            ImageInfo imageInfo,
            int size = 120,
            CancellationToken cancellationToken = default,
            PdfRenderPriority pdfPriority = PdfRenderPriority.Thumbnail,
            bool useCache = true)
        {
            long operationId;
            TaskCompletionSource<bool> completion;
            lock (_lifetimeLock)
            {
                if (_disposeState != 0)
                {
                    return Task.FromResult<BitmapSource?>(null);
                }

                operationId = ++_thumbnailLoadSequence;
                completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _activeThumbnailLoads[operationId] = completion;
            }

            return LoadThumbnailTrackedAsync(
                operationId,
                completion,
                imageInfo,
                size,
                cancellationToken,
                pdfPriority,
                useCache);
        }

        private async Task<BitmapSource?> LoadThumbnailTrackedAsync(
            long operationId,
            TaskCompletionSource<bool> completion,
            ImageInfo imageInfo,
            int size,
            CancellationToken cancellationToken,
            PdfRenderPriority pdfPriority,
            bool useCache)
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _disposeCts.Token);

            try
            {
                return await LoadThumbnailCoreAsync(imageInfo, size, linkedCts.Token, pdfPriority, useCache);
            }
            finally
            {
                lock (_lifetimeLock)
                {
                    _activeThumbnailLoads.Remove(operationId);
                }
                completion.TrySetResult(true);
            }
        }

        private async Task<BitmapSource?> LoadThumbnailCoreAsync(
            ImageInfo imageInfo,
            int size,
            CancellationToken cancellationToken,
            PdfRenderPriority pdfPriority,
            bool useCache)
        {
            var cacheKey = imageInfo.SourceKind == ImageSourceKind.PdfPage
                ? $"{imageInfo.CacheKey}|thumb={size}"
                : imageInfo.CacheKey;

            BitmapSource? cached = null;
            if (useCache && TryGetAndTouchThumbnail(cacheKey, out cached))
            {
                return cached;
            }

            try
            {
                await _loadSemaphore.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            try
            {
                if (useCache && TryGetAndTouchThumbnail(cacheKey, out cached))
                {
                    return cached;
                }

                BitmapSource? thumbnail;
                try
                {
                    if (imageInfo.SourceKind == ImageSourceKind.PdfPage)
                    {
                        thumbnail = await _pdfService.RenderThumbnailAsync(
                            imageInfo,
                            size,
                            pdfPriority,
                            cancellationToken);
                    }
                    else
                    {
                        thumbnail = await Task.Run(() =>
                        {
                            try
                            {
                                var bitmap = LoadBitmap(imageInfo, size);

                                if (bitmap == null)
                                {
                                    return null;
                                }

                                imageInfo.Width = bitmap.PixelWidth;
                                imageInfo.Height = bitmap.PixelHeight;

                                return bitmap;
                            }
                            catch (OperationCanceledException)
                            {
                                throw;
                            }
                            catch (Exception ex)
                            {
                                imageInfo.HasError = true;
                                imageInfo.ErrorMessage = ex.Message;
                                return null;
                            }
                        }, cancellationToken);
                    }
                }
                catch (OperationCanceledException)
                {
                    return null;
                }

                if (thumbnail != null && useCache)
                {
                    AddThumbnailToCache(cacheKey, thumbnail);
                }

                return thumbnail;
            }
            finally
            {
                _loadSemaphore.Release();
            }
        }

        private bool TryGetAndTouch(string cacheKey, out BitmapSource? value)
        {
            return _imageCache.TryGetValue(cacheKey, out value);
        }

        public Task<BitmapSource?> LoadImageAsync(
            ImageInfo imageInfo,
            int? maxSize = null,
            CancellationToken cancellationToken = default,
            PdfRenderPriority pdfPriority = PdfRenderPriority.Normal)
        {
            return LoadImageAsync(imageInfo, DecodeTarget.Width(maxSize), cancellationToken, pdfPriority);
        }

        public Task<BitmapSource?> LoadImageFitAsync(
            ImageInfo imageInfo,
            int boxWidth,
            int boxHeight,
            CancellationToken cancellationToken = default)
        {
            return LoadImageAsync(
                imageInfo,
                new DecodeTarget(null, boxWidth, boxHeight),
                cancellationToken,
                PdfRenderPriority.Normal);
        }

        private async Task<BitmapSource?> LoadImageAsync(
            ImageInfo imageInfo,
            DecodeTarget target,
            CancellationToken cancellationToken,
            PdfRenderPriority pdfPriority)
        {
            var cacheKey = target.CacheKeyFor(imageInfo.CacheKey);

            if (TakeStartupPrefetch(cacheKey) is { } prefetched)
            {
                var bitmap = await prefetched;
                if (bitmap != null)
                {
                    AddToCache(cacheKey, bitmap);
                    (imageInfo.Width, imageInfo.Height) = GetOriginalPixelSize(bitmap);
                    return bitmap;
                }
            }

            if (TryGetAndTouch(cacheKey, out var cached))
            {
                return cached;
            }

            InFlightImageLoad load;
            lock (_lifetimeLock)
            {
                if (_disposeState != 0)
                {
                    return null;
                }

                load = _inFlightImageLoads.GetOrAdd(
                    cacheKey,
                    _ => CreateInFlightImageLoad(cacheKey, imageInfo, target, pdfPriority));
            }

            try
            {
                return await load.Task.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }

        private InFlightImageLoad CreateInFlightImageLoad(
            string cacheKey,
            ImageInfo imageInfo,
            DecodeTarget target,
            PdfRenderPriority pdfPriority)
        {
            var cts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
            _loadingTasks[cacheKey] = cts;
            var task = LoadImageCoreAsync(cacheKey, imageInfo, target, pdfPriority, cts);
            return new InFlightImageLoad(cts, task);
        }

        private async Task<BitmapSource?> LoadImageCoreAsync(
            string cacheKey,
            ImageInfo imageInfo,
            DecodeTarget target,
            PdfRenderPriority pdfPriority,
            CancellationTokenSource cts)
        {
            var token = cts.Token;
            var maxSize = target.MaxWidth;

            bool semaphoreAcquired = false;
            try
            {
                await _loadSemaphore.WaitAsync(token);
                semaphoreAcquired = true;

                if (TryGetAndTouch(cacheKey, out var cached))
                {
                    return cached;
                }

                imageInfo.IsLoading = true;

                BitmapSource? image;
                try
                {
                    if (imageInfo.SourceKind == ImageSourceKind.PdfPage)
                    {
                        image = await _pdfService.RenderPageAsync(
                            imageInfo,
                            maxSize,
                            pdfPriority,
                            token);
                    }
                    else
                    {
                        image = await Task.Run(() =>
                        {
                            try
                            {
                                token.ThrowIfCancellationRequested();
                                var bitmap = LoadBitmap(imageInfo, target);

                                if (bitmap == null)
                                {
                                    return null;
                                }

                                token.ThrowIfCancellationRequested();
                                (imageInfo.Width, imageInfo.Height) = GetOriginalPixelSize(bitmap);

                                return bitmap;
                            }
                            catch (OperationCanceledException)
                            {
                                throw;
                            }
                            catch (Exception ex)
                            {
                                imageInfo.HasError = true;
                                imageInfo.ErrorMessage = ex.Message;
                                return null;
                            }
                        }, token);
                    }
                }
                catch (OperationCanceledException)
                {
                    return null;
                }

                token.ThrowIfCancellationRequested();
                if (image != null)
                {
                    AddToCache(cacheKey, image);
                }

                return image;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            finally
            {
                imageInfo.IsLoading = false;
                RemoveLoadingTaskIfCurrent(cacheKey, cts);
                _inFlightImageLoads.TryRemove(cacheKey, out _);
                cts.Dispose();

                if (semaphoreAcquired)
                {
                    _loadSemaphore.Release();
                }
            }
        }

        private void RemoveLoadingTaskIfCurrent(string cacheKey, CancellationTokenSource cts)
        {
            if (_loadingTasks.TryGetValue(cacheKey, out var current) &&
                ReferenceEquals(current, cts))
            {
                _loadingTasks.TryRemove(cacheKey, out _);
            }
        }

        public void CancelLoading(string filePath)
        {
            var keys = _loadingTasks.Keys
                .Where(key => IsLoadingTaskKeyForBaseKey(key, filePath))
                .ToList();

            foreach (var key in keys)
            {
                _inFlightImageLoads.TryRemove(key, out _);
                if (_loadingTasks.TryRemove(key, out var cts))
                {
                    cts.Cancel();
                }
            }
        }

        public void PreloadImages(
            IEnumerable<ImageInfo> images,
            CancellationToken cancellationToken = default,
            int? maxSize = null,
            PdfRenderPriority pdfPriority = PdfRenderPriority.Normal)
        {
            foreach (var image in images)
            {
                if (cancellationToken.IsCancellationRequested) break;
                _ = LoadImageAsync(image, maxSize, cancellationToken, pdfPriority);
            }
        }
        public BitmapSource RotateImage(BitmapSource source, double angle)
        {
            var transform = new System.Windows.Media.RotateTransform(angle);
            var rotated = new TransformedBitmap(source, transform);
            rotated.Freeze();
            return rotated;
        }

        public BitmapSource? LoadImage(string filePath)
        {
            try
            {
                if (PreferBitmapImage(filePath))
                {
                    try
                    {
                        return LoadWithBitmapImage(filePath);
                    }
                    catch
                    {
                        return LoadWithMagickNet(filePath);
                    }
                }

                return LoadWithMagickNet(filePath);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"載入圖片失敗: {ex.Message}");
                return null;
            }
        }

        public BitmapSource? LoadThumbnail(string filePath, int size = 120)
        {
            if (_thumbnailCache.TryGetValue(filePath, out var cached))
            {
                return cached;
            }

            try
            {
                BitmapSource? bitmap;
                if (PreferBitmapImage(filePath))
                {
                    try
                    {
                        bitmap = LoadWithBitmapImage(filePath, size);
                    }
                    catch
                    {
                        bitmap = LoadWithMagickNet(filePath, size);
                    }
                }
                else
                {
                    bitmap = LoadWithMagickNet(filePath, size);
                }

                if (bitmap == null)
                {
                    return null;
                }

                AddThumbnailToCache(filePath, bitmap);
                return bitmap;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"載入縮圖失敗: {ex.Message}");
                return null;
            }
        }

        private void AddToCache(string key, BitmapSource image)
        {
            _imageCache.Set(key, image);
        }

        private void AddThumbnailToCache(string key, BitmapSource thumbnail)
        {
            _thumbnailCache.Set(key, thumbnail);
        }

        private static long EstimateBitmapBytes(BitmapSource image)
        {
            var bitsPerPixel = image.Format.BitsPerPixel;
            if (bitsPerPixel <= 0)
            {
                bitsPerPixel = 32;
            }

            var stride = ((long)image.PixelWidth * bitsPerPixel + 31) / 32 * 4;
            return Math.Max(1, stride * image.PixelHeight);
        }

        private static string RemoveLoadingTaskSuffix(string cacheKey)
        {
            var loadingSuffixIndex = cacheKey.IndexOf("|load=", StringComparison.Ordinal);
            return loadingSuffixIndex >= 0 ? cacheKey[..loadingSuffixIndex] : cacheKey;
        }

        private static bool IsLoadingTaskKeyForBaseKey(string loadingTaskKey, string baseKey)
        {
            var cacheKey = RemoveLoadingTaskSuffix(loadingTaskKey);
            return TryGetImageCacheSuffix(cacheKey, baseKey, out _);
        }

        public void SaveRotatedImage(string filePath, BitmapSource rotatedImage)
        {
            try
            {
                BitmapEncoder encoder = Path.GetExtension(filePath).ToLower() switch
                {
                    ".jpg" or ".jpeg" => new JpegBitmapEncoder { QualityLevel = 95 },
                    ".png" => new PngBitmapEncoder(),
                    ".bmp" => new BmpBitmapEncoder(),
                    ".gif" => new GifBitmapEncoder(),
                    ".tiff" or ".tif" => new TiffBitmapEncoder(),
                    _ => new PngBitmapEncoder()
                };

                encoder.Frames.Add(BitmapFrame.Create(rotatedImage));

                using var stream = new FileStream(filePath, FileMode.Create, FileAccess.Write);
                encoder.Save(stream);

                _imageCache.Remove(filePath);
                _thumbnailCache.Remove(filePath);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"儲存圖片失敗: {ex.Message}");
                throw;
            }
        }

        private BitmapEncoder GetEncoderForExtension(string extension)
        {
            return extension.ToLower() switch
            {
                ".jpg" or ".jpeg" => new JpegBitmapEncoder { QualityLevel = 95 },
                ".png" => new PngBitmapEncoder(),
                ".bmp" => new BmpBitmapEncoder(),
                ".gif" => new GifBitmapEncoder(),
                ".tiff" or ".tif" => new TiffBitmapEncoder(),
                _ => new PngBitmapEncoder()
            };
        }

        private sealed record ExtractCacheItem(string CacheKey, string FilePath, long SizeBytes);

        public void RenameCacheKey(string oldBaseKey, string newBaseKey)
        {
            if (string.IsNullOrWhiteSpace(oldBaseKey) || string.IsNullOrWhiteSpace(newBaseKey))
            {
                return;
            }

            if (string.Equals(oldBaseKey, newBaseKey, StringComparison.Ordinal))
            {
                return;
            }

            _thumbnailCache.Rename(oldBaseKey, newBaseKey);
            RenameImageCacheKeys(oldBaseKey, newBaseKey);
        }

        private void RenameImageCacheKeys(string oldBaseKey, string newBaseKey)
        {
            var keys = _imageCache.KeysSnapshot()
                .Where(key => TryGetImageCacheSuffix(key, oldBaseKey, out _))
                .ToList();

            foreach (var key in keys)
            {
                if (!TryGetImageCacheSuffix(key, oldBaseKey, out var suffix))
                {
                    continue;
                }

                var newKey = newBaseKey + suffix;
                _imageCache.Rename(key, newKey);
            }
        }

        private static bool TryGetImageCacheSuffix(string cacheKey, string baseKey, out string suffix)
        {
            suffix = string.Empty;
            if (string.Equals(cacheKey, baseKey, StringComparison.Ordinal))
            {
                return true;
            }

            if (!cacheKey.StartsWith(baseKey, StringComparison.Ordinal))
            {
                return false;
            }

            if (cacheKey.Length <= baseKey.Length + 1 || cacheKey[baseKey.Length] != '_')
            {
                return false;
            }

            var sizePart = cacheKey[(baseKey.Length + 1)..];
            if (string.IsNullOrWhiteSpace(sizePart) || !IsCacheSizeSuffix(sizePart))
            {
                return false;
            }

            suffix = cacheKey[baseKey.Length..];
            return true;
        }

        private static bool IsCacheSizeSuffix(string sizePart)
        {
            if (sizePart.StartsWith("fit", StringComparison.Ordinal))
            {
                var dims = sizePart[3..].Split('x');
                return dims.Length == 2 && dims.All(IsAllDigits);
            }

            return IsAllDigits(sizePart);

            static bool IsAllDigits(string text) => text.Length > 0 && text.All(char.IsDigit);
        }

        public void ClearCache()
        {
            _imageCache.Clear();
            _thumbnailCache.Clear();

            _archiveBackendCache.Clear();
            _archivePasswordCache.Clear();
            _archivePasswordLocks.Clear();
            _archivePasswordCancelled.Clear();

            ClearExtractCache();
        }

        public void Dispose()
        {
            _ = DisposeAsync();
        }

        public ValueTask DisposeAsync()
        {
            lock (_lifetimeLock)
            {
                if (_disposeTask != null)
                {
                    return new ValueTask(_disposeTask);
                }

                _disposeState = 1;
                _disposeCts.Cancel();
                foreach (var cts in _loadingTasks.Values)
                {
                    cts.Cancel();
                }

                var activeLoads = _inFlightImageLoads.Values
                    .Select(load => (Task)load.Task)
                    .Concat(_activeThumbnailLoads.Values.Select(load => (Task)load.Task))
                    .ToArray();

                _disposeTask = Task.Run(() => CompleteDisposeAsync(activeLoads));
                return new ValueTask(_disposeTask);
            }
        }

        private async Task CompleteDisposeAsync(Task[] activeLoads)
        {
            try
            {
                await Task.WhenAll(activeLoads).ConfigureAwait(false);
            }
            catch
            {
            }

            _loadingTasks.Clear();
            _inFlightImageLoads.Clear();
            _loadSemaphore.Dispose();

            await _pdfService.DisposeAsync().ConfigureAwait(false);
            _disposeCts.Dispose();
            ClearCache();
        }

        public static int GetGifFrameCount(string filePath)
        {
            try
            {
                var ext = Path.GetExtension(filePath);
                if (!string.Equals(ext, ".gif", StringComparison.OrdinalIgnoreCase))
                    return 1;

                using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                return GetGifFrameCountFromStream(stream);
            }
            catch
            {
                return 1;
            }
        }

        public void ClosePdf(string pdfPath)
        {
            _pdfService.CloseDocument(pdfPath);
        }

        public static int GetGifFrameCount(byte[] data)
        {
            try
            {
                using var stream = new MemoryStream(data, writable: false);
                return GetGifFrameCountFromStream(stream);
            }
            catch
            {
                return 1;
            }
        }

        public static int GetGifFrameCountFromStream(Stream stream)
        {
            try
            {
                var decoder = new GifBitmapDecoder(
                    stream,
                    BitmapCreateOptions.DelayCreation,
                    BitmapCacheOption.None);
                return decoder.Frames.Count;
            }
            catch
            {
                return 1;
            }
        }

        public static byte[]? LoadGifData(string filePath)
        {
            try
            {
                return File.ReadAllBytes(filePath);
            }
            catch
            {
                return null;
            }
        }

        public byte[]? LoadGifDataFromArchive(ImageInfo imageInfo)
        {
            if (imageInfo.SourceKind != ImageSourceKind.ZipEntry)
                return null;

            try
            {
                return LoadArchiveEntryBytes(imageInfo.ArchivePath!, imageInfo.ArchiveEntryPath!);
            }
            catch
            {
                return null;
            }
        }

        private byte[]? LoadArchiveEntryBytes(string archivePath, string entryPath)
        {
            try
            {
                using var archive = ZipFile.OpenRead(archivePath);
                var entry = archive.GetEntry(entryPath);
                if (entry == null) return null;

                using var stream = entry.Open();
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                return ms.ToArray();
            }
            catch
            {
                return null;
            }
        }

        private static BitmapSource NormalizeDpi(BitmapSource source)
        {
            if (source == null) return source;

            double dpiX = source.DpiX;
            double dpiY = source.DpiY;

            if (dpiX >= 10 && dpiX <= 1000 && dpiY >= 10 && dpiY <= 1000)
                return source;

            try
            {
                int width = source.PixelWidth;
                int height = source.PixelHeight;

                var formattedSource = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
                formattedSource.Freeze();

                int stride = width * 4;
                byte[] pixels = new byte[height * stride];
                formattedSource.CopyPixels(pixels, stride, 0);

                var result = BitmapSource.Create(
                    width, height,
                    96, 96,
                    PixelFormats.Bgra32,
                    null,
                    pixels,
                    stride);

                result.Freeze();
                return result;
            }
            catch
            {
                return source;
            }
        }

    }

    public class NaturalStringComparer : IComparer<string>
    {
        public int Compare(string? x, string? y)
        {
            if (x == null && y == null) return 0;
            if (x == null) return -1;
            if (y == null) return 1;

            int ix = 0, iy = 0;

            while (ix < x.Length && iy < y.Length)
            {
                if (char.IsDigit(x[ix]) && char.IsDigit(y[iy]))
                {
                    var numX = ExtractNumber(x, ref ix);
                    var numY = ExtractNumber(y, ref iy);

                    if (numX != numY)
                        return numX.CompareTo(numY);
                }
                else
                {
                    var charCompare = char.ToLowerInvariant(x[ix]).CompareTo(char.ToLowerInvariant(y[iy]));
                    if (charCompare != 0)
                        return charCompare;

                    ix++;
                    iy++;
                }
            }

            return x.Length.CompareTo(y.Length);
        }
        private static long ExtractNumber(string s, ref int index)
        {
            var start = index;
            while (index < s.Length && char.IsDigit(s[index]))
                index++;

            if (long.TryParse(s.Substring(start, index - start), out var result))
                return result;

            return 0;
        }

    }
}
