using ImageViewer.Controls.Waterfall;
using ImageViewer.Models;
using ImageViewer.Services;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ImageViewer.ViewModels
{
    public partial class MainViewModel
    {
        private const long WaterfallThumbnailPixelBudget = 48_000_000;

        private const int WaterfallThumbnailWorkers = 3;

        private readonly LinkedList<ImageInfo> _waterfallThumbnailLru = new();
        private readonly Dictionary<ImageInfo, LinkedListNode<ImageInfo>> _waterfallThumbnailNodes = new();
        private long _waterfallThumbnailPixels;
        private HashSet<ImageInfo> _waterfallVisible = new();
        private CancellationTokenSource? _waterfallThumbnailCts;
        private CancellationTokenSource? _waterfallDimensionCts;
        private Task? _waterfallDimensionTask;

        partial void OnImagesChanged(ObservableCollection<ImageInfo> value)
        {
            _waterfallThumbnailCts?.Cancel();
            _waterfallThumbnailCts = null;
            _waterfallDimensionCts?.Cancel();
            _waterfallDimensionCts = null;
            _waterfallDimensionTask = null;
            _waterfallThumbnailLru.Clear();
            _waterfallThumbnailNodes.Clear();
            _waterfallThumbnailPixels = 0;
            _waterfallVisible = new HashSet<ImageInfo>();
            ReturnToWaterfallOnEscape = false;

            ResetMangaPageCache();
        }

        public void RequestWaterfallThumbnails(IReadOnlyList<WaterfallThumbnailRequest> requests)
        {
            EnsureWaterfallDimensionScan();

            _waterfallVisible = new HashSet<ImageInfo>(requests.Select(r => r.Item));
            foreach (var request in requests)
            {
                TouchWaterfallThumbnail(request.Item);
            }

            var pending = requests
                .Where(r => NeedsWaterfallThumbnail(r.Item, r.DecodeWidth))
                .ToList();

            _waterfallThumbnailCts?.Cancel();
            if (pending.Count == 0)
            {
                _waterfallThumbnailCts = null;
                return;
            }

            var cts = CancellationTokenSource.CreateLinkedTokenSource(_thumbnailCts?.Token ?? CancellationToken.None);
            _waterfallThumbnailCts = cts;
            _ = LoadWaterfallThumbnailsAsync(pending, cts.Token);
        }

        private static bool NeedsWaterfallThumbnail(ImageInfo item, int decodeWidth)
        {
            var current = item.WaterfallThumbnail;
            if (current == null)
            {
                return true;
            }

            return current.PixelWidth + 32 < decodeWidth &&
                   current.PixelWidth < GetOriginalWidthHint(item, current);
        }

        private static int GetOriginalWidthHint(ImageInfo item, BitmapSource current)
        {
            var (originalWidth, _) = ImageService.GetOriginalPixelSize(current);
            if (originalWidth > 0)
            {
                return originalWidth;
            }

            return item.OriginalWidth > 0 ? item.OriginalWidth : int.MaxValue;
        }

        private async Task LoadWaterfallThumbnailsAsync(List<WaterfallThumbnailRequest> pending, CancellationToken token)
        {
            var next = -1;

            async Task Worker()
            {
                while (!token.IsCancellationRequested)
                {
                    var index = Interlocked.Increment(ref next);
                    if (index >= pending.Count)
                    {
                        return;
                    }

                    var (item, width) = pending[index];
                    try
                    {
                        var priority = item.SourceKind == ImageSourceKind.PdfPage
                            ? PdfRenderPriority.High
                            : PdfRenderPriority.Thumbnail;
                        var bitmap = await _imageService.LoadThumbnailAsync(item, width, token, priority, useCache: false);
                        if (bitmap == null)
                        {
                            continue;
                        }

                        await Application.Current.Dispatcher.InvokeAsync(
                            () => ApplyWaterfallThumbnail(item, bitmap),
                            DispatcherPriority.Background);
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

            var workers = new Task[Math.Min(WaterfallThumbnailWorkers, pending.Count)];
            for (var i = 0; i < workers.Length; i++)
            {
                workers[i] = Worker();
            }

            try
            {
                await Task.WhenAll(workers);
            }
            catch
            {
            }
        }

        private void ApplyWaterfallThumbnail(ImageInfo item, BitmapSource bitmap)
        {
            if (!_waterfallThumbnailNodes.ContainsKey(item) && !_waterfallVisible.Contains(item))
            {
                return;
            }

            var old = item.WaterfallThumbnail;
            if (old != null)
            {
                _waterfallThumbnailPixels -= (long)old.PixelWidth * old.PixelHeight;
            }

            RecordOriginalSize(item, bitmap);
            item.WaterfallThumbnail = bitmap;
            _waterfallThumbnailPixels += (long)bitmap.PixelWidth * bitmap.PixelHeight;
            TouchWaterfallThumbnail(item);
            TrimWaterfallThumbnails();
        }

        private void TouchWaterfallThumbnail(ImageInfo item)
        {
            if (_waterfallThumbnailNodes.TryGetValue(item, out var node))
            {
                _waterfallThumbnailLru.Remove(node);
                _waterfallThumbnailLru.AddFirst(node);
            }
            else
            {
                _waterfallThumbnailNodes[item] = _waterfallThumbnailLru.AddFirst(item);
            }
        }

        private void TrimWaterfallThumbnails()
        {
            var node = _waterfallThumbnailLru.Last;
            while (_waterfallThumbnailPixels > WaterfallThumbnailPixelBudget && node != null)
            {
                var previous = node.Previous;
                var item = node.Value;
                if (!_waterfallVisible.Contains(item))
                {
                    var bitmap = item.WaterfallThumbnail;
                    if (bitmap != null)
                    {
                        _waterfallThumbnailPixels -= (long)bitmap.PixelWidth * bitmap.PixelHeight;
                        item.WaterfallThumbnail = null;
                    }

                    _waterfallThumbnailLru.Remove(node);
                    _waterfallThumbnailNodes.Remove(item);
                }

                node = previous;
            }
        }

        private static void RecordOriginalSize(ImageInfo item, BitmapSource bitmap)
        {
            if (item.OriginalWidth > 0 && item.OriginalHeight > 0)
            {
                return;
            }

            var (width, height) = ImageService.GetOriginalPixelSize(bitmap);
            if (width > 0 && height > 0)
            {
                item.OriginalWidth = width;
                item.OriginalHeight = height;
            }
        }

        private void EnsureWaterfallDimensionScan()
        {
            if (_waterfallDimensionTask is { IsCompleted: false })
            {
                return;
            }

            var center = Math.Clamp(CurrentIndex, 0, Math.Max(0, Images.Count - 1));
            var pending = Images
                .Select((image, index) => (image, index))
                .Where(x => !x.image.DimensionsProbed &&
                            x.image.SourceKind == ImageSourceKind.File &&
                            (x.image.OriginalWidth <= 0 || x.image.OriginalHeight <= 0))
                .OrderBy(x => Math.Abs(x.index - center))
                .Select(x => x.image)
                .ToList();

            if (pending.Count == 0)
            {
                return;
            }

            foreach (var image in pending)
            {
                image.DimensionsProbed = true;
            }

            _waterfallDimensionCts?.Cancel();
            var cts = new CancellationTokenSource();
            _waterfallDimensionCts = cts;
            var dispatcher = Application.Current.Dispatcher;
            _waterfallDimensionTask = Task.Run(() => ScanWaterfallDimensions(pending, dispatcher, cts.Token));
        }

        private static void ScanWaterfallDimensions(List<ImageInfo> pending, Dispatcher dispatcher, CancellationToken token)
        {
            var results = new ConcurrentQueue<(ImageInfo Image, int Width, int Height)>();
            var lastFlush = Environment.TickCount64;

            void Flush()
            {
                if (results.IsEmpty)
                {
                    return;
                }

                var batch = new List<(ImageInfo Image, int Width, int Height)>();
                while (results.TryDequeue(out var r))
                {
                    batch.Add(r);
                }

                dispatcher.InvokeAsync(() =>
                {
                    foreach (var (image, width, height) in batch)
                    {
                        if (image.OriginalWidth <= 0 || image.OriginalHeight <= 0)
                        {
                            image.OriginalWidth = width;
                            image.OriginalHeight = height;
                        }
                    }
                }, DispatcherPriority.Background);
            }

            try
            {
                Parallel.ForEach(
                    pending,
                    new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = token },
                    image =>
                    {
                        if (ImageService.TryReadImageDimensions(image, out var width, out var height))
                        {
                            results.Enqueue((image, width, height));
                        }

                        var now = Environment.TickCount64;
                        var previous = Interlocked.Read(ref lastFlush);
                        if (now - previous >= 150 &&
                            Interlocked.CompareExchange(ref lastFlush, now, previous) == previous)
                        {
                            Flush();
                        }
                    });
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
            }

            if (!token.IsCancellationRequested)
            {
                Flush();
            }
        }
    }
}
