using ImageViewer.Models;
using ImageViewer.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ImageViewer.ViewModels
{
    public partial class MainViewModel
    {
        private bool _isMangaIndexFromScroll;
        private CancellationTokenSource? _mangaExifCts;
        private int _pendingMangaReadingIndex = -1;
        private double _pendingMangaReadingRatio;

        public bool IsMangaIndexFromScroll => _isMangaIndexFromScroll;

        public void SetMangaReadingPosition(int index, double ratioInPage)
        {
            if (!IsMangaMode || ShowWaterfallView || index < 0 || index >= Images.Count)
            {
                return;
            }

            if (index != CurrentIndex)
            {
                var image = Images[index];
                _isMangaIndexFromScroll = true;
                _suppressIndexChangeHandling = true;
                try
                {
                    CurrentIndex = index;
                }
                finally
                {
                    _suppressIndexChangeHandling = false;
                    _isMangaIndexFromScroll = false;
                }

                if (CurrentImage != null && !ReferenceEquals(CurrentImage, image))
                {
                    CurrentImage.IsCurrent = false;
                }

                CurrentImage = image;
                image.IsCurrent = true;
                image.IsBookmarked = Settings.Bookmarks.Any(b => b.Type == BookmarkType.Image &&
                                                                 b.FilePath == image.CacheKey);
                OnPropertyChanged(nameof(PositionText));
                StatusMessage = $"{image.FileName} - {image.DimensionsFormatted} - {image.FileSizeFormatted}";

                _mangaExifCts?.Cancel();
                _mangaExifCts = new CancellationTokenSource();
                _ = UpdateExifAsync(image, _mangaExifCts.Token);
            }

            SaveReadingPosition(index, Math.Clamp(ratioInPage, 0, 1));
        }

        private void PrepareMangaReadingRatio(string path, int targetIndex, bool restored)
        {
            _pendingMangaReadingIndex = -1;
            _pendingMangaReadingRatio = 0;
            if (!restored ||
                !Settings.RememberReadingPosition ||
                !Settings.ReadingPositions.TryGetValue(path, out var savedIndex) ||
                savedIndex != targetIndex ||
                !Settings.MangaReadingOffsets.TryGetValue(path, out var ratio) ||
                ratio <= 0 || ratio >= 1)
            {
                return;
            }

            _pendingMangaReadingIndex = targetIndex;
            _pendingMangaReadingRatio = ratio;
        }

        public double TakeMangaReadingRatio(int index)
        {
            var ratio = _pendingMangaReadingIndex == index ? _pendingMangaReadingRatio : 0;
            _pendingMangaReadingIndex = -1;
            _pendingMangaReadingRatio = 0;
            return ratio;
        }

        private static bool IsClearlyLandscape(int width, int height) => width > height;

        private void SaveReadingPosition(int index, double mangaRatio)
        {
            if (!Settings.RememberReadingPosition ||
                string.IsNullOrEmpty(CurrentFolderPath) ||
                _suppressReadingPositionSave)
            {
                return;
            }

            Settings.ReadingPositions[CurrentFolderPath] = index;
            if (mangaRatio > 0)
            {
                Settings.MangaReadingOffsets[CurrentFolderPath] = Math.Round(mangaRatio, 4);
            }
            else
            {
                Settings.MangaReadingOffsets.Remove(CurrentFolderPath);
            }

            _settingsSaveTimer.Stop();
            _settingsSaveTimer.Start();
        }

        private const int MangaPrefetchPages = 3;

        private const int MangaDecodeWorkers = 3;

        private const long MangaPagePixelBudget = 150_000_000;

        private const int MangaMaxSliceHeight = 4096;

        private const int MangaDecodeWidthStep = 256;
        private const int MangaMinDecodeWidth = 512;
        private const int MangaMaxDecodeWidth = 4096;

        private int _mangaDecodeWidth = 1600;
        private readonly LinkedList<ImageInfo> _mangaPageLru = new();
        private readonly Dictionary<ImageInfo, LinkedListNode<ImageInfo>> _mangaPageNodes = new();
        private long _mangaPagePixels;

        public static int ToMangaDecodeWidth(double pixelWidth)
        {
            var steps = Math.Ceiling(Math.Max(1, pixelWidth) / MangaDecodeWidthStep);
            return (int)Math.Clamp(steps * MangaDecodeWidthStep, MangaMinDecodeWidth, MangaMaxDecodeWidth);
        }

        public bool SetMangaDecodeWidth(int pixelWidth)
        {
            var width = Math.Clamp(pixelWidth, MangaMinDecodeWidth, MangaMaxDecodeWidth);
            if (width == _mangaDecodeWidth)
            {
                return false;
            }

            var increased = width > _mangaDecodeWidth;
            _mangaDecodeWidth = width;
            return increased;
        }

        public bool IsMangaPageReady(ImageInfo image)
        {
            if (!image.HasMangaPage)
            {
                return false;
            }

            var decoded = image.MangaDecodedWidth;
            if (decoded <= 0 || decoded + 32 >= _mangaDecodeWidth)
            {
                return true;
            }

            return image.OriginalWidth > 0 &&
                   image.SourceKind != ImageSourceKind.PdfPage &&
                   decoded >= image.OriginalWidth;
        }

        public void RequestMangaViewportImages(int centerIndex)
        {
            if (!IsMangaMode || ShowWaterfallView || Images.Count == 0)
            {
                return;
            }

            if (centerIndex < 0 || centerIndex >= Images.Count)
            {
                centerIndex = Math.Clamp(CurrentIndex, 0, Images.Count - 1);
            }

            var start = Math.Max(0, centerIndex - MangaPrefetchPages);
            var end = Math.Min(Images.Count - 1, centerIndex + MangaPrefetchPages);
            StartMangaLoad(start, end, centerIndex, new[] { centerIndex });
        }

        public void RequestMangaVisibleImages(IReadOnlyList<int> visibleIndexes)
        {
            if (!IsMangaMode || ShowWaterfallView || Images.Count == 0 || visibleIndexes.Count == 0)
            {
                return;
            }

            var valid = visibleIndexes
                .Where(index => index >= 0 && index < Images.Count)
                .Distinct()
                .OrderBy(index => index)
                .ToList();
            if (valid.Count == 0)
            {
                return;
            }

            var start = Math.Max(0, valid[0] - MangaPrefetchPages);
            var end = Math.Min(Images.Count - 1, valid[^1] + MangaPrefetchPages);
            StartMangaLoad(start, end, valid[valid.Count / 2], valid);
        }

        private void StartMangaLoad(int start, int end, int centerIndex, IReadOnlyCollection<int> priorityIndexes)
        {
            EnsureWaterfallDimensionScan();

            _mangaViewportCts?.Cancel();
            _mangaViewportCts?.Dispose();
            _mangaViewportCts = new CancellationTokenSource();
            _ = LoadMangaPagesSafeAsync(start, end, centerIndex, priorityIndexes, _mangaViewportCts.Token);
        }

        private async Task LoadMangaPagesSafeAsync(
            int start,
            int end,
            int centerIndex,
            IReadOnlyCollection<int> priorityIndexes,
            CancellationToken token)
        {
            try
            {
                await LoadMangaPagesAsync(start, end, centerIndex, priorityIndexes, token);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                StatusMessage = $"漫畫模式載入失敗: {ex.Message}";
            }
        }

        private async Task LoadMangaPagesAsync(
            int start,
            int end,
            int centerIndex,
            IReadOnlyCollection<int> priorityIndexes,
            CancellationToken token)
        {
            var images = Images;
            var priority = new HashSet<int>(priorityIndexes);
            var order = Enumerable.Range(start, end - start + 1)
                .OrderBy(index => priority.Contains(index) ? 0 : 1)
                .ThenBy(index => Math.Abs(index - centerIndex))
                .ThenBy(index => index)
                .ToArray();

            for (var i = order.Length - 1; i >= 0; i--)
            {
                if (order[i] < images.Count)
                {
                    TouchMangaPage(images[order[i]]);
                }
            }

            var decodeWidth = _mangaDecodeWidth;
            var next = -1;

            async Task Worker()
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    var slot = Interlocked.Increment(ref next);
                    if (slot >= order.Length)
                    {
                        return;
                    }

                    var index = order[slot];
                    if (!ReferenceEquals(images, Images) || index >= images.Count)
                    {
                        return;
                    }

                    var image = images[index];
                    if (IsMangaPageReady(image))
                    {
                        continue;
                    }

                    var bitmap = await _imageService.LoadImageAsync(
                        image,
                        decodeWidth,
                        token,
                        priority.Contains(index) ? PdfRenderPriority.High : PdfRenderPriority.Normal);
                    token.ThrowIfCancellationRequested();
                    if (bitmap != null && ReferenceEquals(images, Images))
                    {
                        await SetMangaPageAsync(image, bitmap, token);
                    }
                }
            }

            var workers = new Task[MangaDecodeWorkers];
            for (var i = 0; i < workers.Length; i++)
            {
                workers[i] = Worker();
            }

            await Task.WhenAll(workers);
            TrimMangaPages(start, end);
        }

        private void SetMangaFullImage(ImageInfo image, BitmapSource bitmap)
        {
            if (IsMangaPageReady(image))
            {
                return;
            }

            _ = SetMangaPageSafeAsync(image, bitmap);
        }

        private async Task SetMangaPageSafeAsync(ImageInfo image, BitmapSource bitmap)
        {
            try
            {
                await SetMangaPageAsync(image, bitmap, CancellationToken.None);
            }
            catch (Exception ex)
            {
                StatusMessage = $"漫畫模式載入失敗: {ex.Message}";
            }
        }

        private async Task SetMangaPageAsync(ImageInfo image, BitmapSource bitmap, CancellationToken token)
        {
            RecordMangaOriginalSize(image, bitmap);

            if (bitmap.PixelHeight > MangaMaxSliceHeight)
            {
                var slices = await Task.Run(() => SliceBitmap(bitmap), token);
                token.ThrowIfCancellationRequested();
                image.MangaSlices = slices;
                image.FullImage = null;
            }
            else
            {
                image.FullImage = bitmap;
                image.MangaSlices = null;
            }

            image.MangaDecodedWidth = bitmap.PixelWidth;
            AddMangaPagePixels(image, (long)bitmap.PixelWidth * bitmap.PixelHeight);
        }

        private static void RecordMangaOriginalSize(ImageInfo image, BitmapSource bitmap)
        {
            var (width, height) = ImageService.GetOriginalPixelSize(bitmap);
            if (width <= 0 || height <= 0)
            {
                return;
            }

            if (image.OriginalWidth <= 0 || image.OriginalHeight <= 0)
            {
                image.OriginalWidth = width;
                image.OriginalHeight = height;
            }
            else if (image.SourceKind != ImageSourceKind.PdfPage &&
                     IsClearlyLandscape(image.OriginalWidth, image.OriginalHeight) !=
                     IsClearlyLandscape(bitmap.PixelWidth, bitmap.PixelHeight) &&
                     Math.Abs(image.OriginalWidth - image.OriginalHeight) > Math.Min(image.OriginalWidth, image.OriginalHeight) * 0.05)
            {
                (image.OriginalWidth, image.OriginalHeight) = (image.OriginalHeight, image.OriginalWidth);
            }
        }

        private static IReadOnlyList<BitmapSource> SliceBitmap(BitmapSource source)
        {
            BitmapSource bgra = source;
            if (source.Format != PixelFormats.Bgra32 &&
                source.Format != PixelFormats.Pbgra32 &&
                source.Format != PixelFormats.Bgr32)
            {
                var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
                converted.Freeze();
                bgra = converted;
            }

            var width = bgra.PixelWidth;
            var height = bgra.PixelHeight;
            var stride = width * 4;
            var count = (height + MangaMaxSliceHeight - 1) / MangaMaxSliceHeight;
            var sliceHeight = (height + count - 1) / count;
            var slices = new List<BitmapSource>(count);
            for (var y = 0; y < height; y += sliceHeight)
            {
                var h = Math.Min(sliceHeight, height - y);
                var pixels = new byte[stride * h];
                bgra.CopyPixels(new System.Windows.Int32Rect(0, y, width, h), pixels, stride, 0);
                var slice = BitmapSource.Create(width, h, bgra.DpiX, bgra.DpiY, bgra.Format, null, pixels, stride);
                slice.Freeze();
                slices.Add(slice);
            }

            return slices;
        }

        private void TouchMangaPage(ImageInfo image)
        {
            if (_mangaPageNodes.TryGetValue(image, out var node))
            {
                _mangaPageLru.Remove(node);
                _mangaPageLru.AddFirst(node);
            }
        }

        private void AddMangaPagePixels(ImageInfo image, long pixels)
        {
            if (_mangaPageNodes.TryGetValue(image, out var node))
            {
                _mangaPageLru.Remove(node);
                _mangaPagePixels -= node.Value.MangaPagePixels;
            }
            else
            {
                node = new LinkedListNode<ImageInfo>(image);
                _mangaPageNodes[image] = node;
            }

            image.MangaPagePixels = pixels;
            _mangaPagePixels += pixels;
            _mangaPageLru.AddFirst(node);
        }

        private void TrimMangaPages(int start, int end)
        {
            var node = _mangaPageLru.Last;
            while (node != null && _mangaPagePixels > MangaPagePixelBudget)
            {
                var previous = node.Previous;
                var image = node.Value;
                var index = image.Number - 1;
                var nearby = index >= start && index <= end &&
                             index < Images.Count && ReferenceEquals(Images[index], image);
                if (!nearby)
                {
                    ReleaseMangaPage(image, node);
                }

                node = previous;
            }
        }

        private void ReleaseMangaPage(ImageInfo image, LinkedListNode<ImageInfo> node)
        {
            _mangaPageLru.Remove(node);
            _mangaPageNodes.Remove(image);
            _mangaPagePixels -= image.MangaPagePixels;
            image.MangaPagePixels = 0;
            image.MangaDecodedWidth = 0;
            image.FullImage = null;
            image.MangaSlices = null;
        }

        private void ReleaseMangaPages()
        {
            _mangaViewportCts?.Cancel();
            var node = _mangaPageLru.First;
            while (node != null)
            {
                var next = node.Next;
                ReleaseMangaPage(node.Value, node);
                node = next;
            }

            _mangaPagePixels = 0;
        }

        private void ResetMangaPageCache()
        {
            _mangaViewportCts?.Cancel();
            _mangaPageLru.Clear();
            _mangaPageNodes.Clear();
            _mangaPagePixels = 0;
        }

}
}
