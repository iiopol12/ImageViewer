using ImageViewer.Models;
using PdfiumViewer;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;

namespace ImageViewer.Services
{
    public enum PdfRenderPriority
    {
        High = 0,
        Normal = 1,
        Thumbnail = 2
    }

    public class PdfService : IDisposable, IAsyncDisposable
    {
        private readonly Dictionary<string, PdfDocument> _documentCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _cacheLock = new();
        private readonly object _renderQueueLock = new();
        private readonly object _disposeLock = new();
        private readonly PriorityQueue<PdfRenderRequest, long> _renderQueue = new();
        private readonly SemaphoreSlim _renderQueueSignal = new(0);
        private readonly CancellationTokenSource _renderQueueCts = new();
        private readonly Task _renderWorker;
        private Task? _disposeTask;
        private int _disposeState;

        private const float DefaultDpi = 150f;
        private const float ThumbnailDpi = 72f;

        private sealed class PdfRenderRequest
        {
            public required PdfRenderPriority Priority { get; init; }
            public required long Sequence { get; init; }
            public required CancellationToken CancellationToken { get; init; }
            public required Func<BitmapSource?> Render { get; init; }
            public required TaskCompletionSource<BitmapSource?> Completion { get; init; }
        }

        private long _renderSequence;

        public PdfService()
        {
            _renderWorker = Task.Run(ProcessRenderQueueAsync);
        }

        public static bool IsPdf(string filePath)
        {
            var ext = Path.GetExtension(filePath);
            return string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase);
        }

        public IReadOnlyList<ImageInfo> ScanPdf(string pdfPath)
        {
            if (!File.Exists(pdfPath))
                return Array.Empty<ImageInfo>();

            var doc = GetOrOpenDocument(pdfPath);
            var pageCount = doc.PageCount;
            if (pageCount <= 0)
                return Array.Empty<ImageInfo>();

            var fileInfo = new FileInfo(pdfPath);
            var estimatedPageSize = fileInfo.Length / pageCount;

            var result = new List<ImageInfo>(pageCount);
            for (int i = 0; i < pageCount; i++)
            {
                var page = new ImageInfo
                {
                    FilePath = pdfPath,
                    SourceKind = ImageSourceKind.PdfPage,
                    PdfPageIndex = i,
                    FileSize = estimatedPageSize,
                    DateModified = fileInfo.LastWriteTime,
                    RelativePath = $"Page {i + 1}"
                };

                try
                {
                    var size = doc.PageSizes[i];
                    if (size.Width > 0 && size.Height > 0)
                    {
                        page.OriginalWidth = (int)Math.Round(size.Width);
                        page.OriginalHeight = (int)Math.Round(size.Height);
                    }
                }
                catch
                {
                }

                result.Add(page);
            }

            return result;
        }

        public int GetPageCount(string pdfPath)
        {
            try
            {
                var doc = GetOrOpenDocument(pdfPath);
                return doc.PageCount;
            }
            catch
            {
                return 0;
            }
        }

        public Task<BitmapSource?> RenderPageAsync(
            string pdfPath,
            int pageIndex,
            int? targetWidth = null,
            PdfRenderPriority priority = PdfRenderPriority.Normal,
            CancellationToken cancellationToken = default)
        {
            return EnqueueRenderAsync(
                priority,
                cancellationToken,
                () => RenderPageCore(pdfPath, pageIndex, targetWidth));
        }

        private BitmapSource? RenderPageCore(string pdfPath, int pageIndex, int? targetWidth)
        {
            try
            {
                lock (_cacheLock)
                {
                    var doc = GetOrOpenDocument(pdfPath);

                    if (pageIndex < 0 || pageIndex >= doc.PageCount)
                        return null;

                    var pageSize = doc.PageSizes[pageIndex];

                    float dpi;
                    if (targetWidth.HasValue && targetWidth.Value > 0)
                    {
                        dpi = targetWidth.Value / (float)pageSize.Width * 72f;
                        dpi = Math.Clamp(dpi, 36f, 300f);
                    }
                    else
                    {
                        dpi = DefaultDpi;
                    }

                    int renderWidth = (int)(pageSize.Width * dpi / 72f);
                    int renderHeight = (int)(pageSize.Height * dpi / 72f);

                    using var image = doc.Render(pageIndex, renderWidth, renderHeight, dpi, dpi, false);

                    return ConvertToBitmapSource(image);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"渲染 PDF 頁面失敗: {ex.Message}");
                return null;
            }
        }

        public Task<BitmapSource?> RenderThumbnailAsync(
            string pdfPath,
            int pageIndex,
            int thumbnailSize = 120,
            PdfRenderPriority priority = PdfRenderPriority.Thumbnail,
            CancellationToken cancellationToken = default)
        {
            return EnqueueRenderAsync(
                priority,
                cancellationToken,
                () => RenderThumbnailCore(pdfPath, pageIndex, thumbnailSize));
        }

        private BitmapSource? RenderThumbnailCore(string pdfPath, int pageIndex, int thumbnailSize)
        {
            try
            {
                lock (_cacheLock)
                {
                    var doc = GetOrOpenDocument(pdfPath);

                    if (pageIndex < 0 || pageIndex >= doc.PageCount)
                        return null;

                    var pageSize = doc.PageSizes[pageIndex];

                    float scale = Math.Min(
                        thumbnailSize / (float)pageSize.Width,
                        thumbnailSize / (float)pageSize.Height);

                    int renderWidth = Math.Max(1, (int)(pageSize.Width * scale));
                    int renderHeight = Math.Max(1, (int)(pageSize.Height * scale));

                    using var image = doc.Render(pageIndex, renderWidth, renderHeight, ThumbnailDpi, ThumbnailDpi, false);
                    return ConvertToBitmapSource(image);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"渲染 PDF 縮圖失敗: {ex.Message}");
                return null;
            }
        }

        public Task<BitmapSource?> RenderPageAsync(
            ImageInfo imageInfo,
            int? targetWidth = null,
            PdfRenderPriority priority = PdfRenderPriority.Normal,
            CancellationToken cancellationToken = default)
        {
            if (imageInfo.SourceKind != ImageSourceKind.PdfPage)
                return Task.FromResult<BitmapSource?>(null);

            return RenderPageAsync(imageInfo.FilePath, imageInfo.PdfPageIndex, targetWidth, priority, cancellationToken);
        }

        public Task<BitmapSource?> RenderThumbnailAsync(
            ImageInfo imageInfo,
            int thumbnailSize = 120,
            PdfRenderPriority priority = PdfRenderPriority.Thumbnail,
            CancellationToken cancellationToken = default)
        {
            if (imageInfo.SourceKind != ImageSourceKind.PdfPage)
                return Task.FromResult<BitmapSource?>(null);

            return RenderThumbnailAsync(imageInfo.FilePath, imageInfo.PdfPageIndex, thumbnailSize, priority, cancellationToken);
        }

        private async Task<BitmapSource?> EnqueueRenderAsync(
            PdfRenderPriority priority,
            CancellationToken cancellationToken,
            Func<BitmapSource?> render)
        {
            if (Volatile.Read(ref _disposeState) != 0 ||
                _renderQueueCts.IsCancellationRequested ||
                cancellationToken.IsCancellationRequested)
            {
                return null;
            }

            var request = new PdfRenderRequest
            {
                Priority = priority,
                Sequence = Interlocked.Increment(ref _renderSequence),
                CancellationToken = cancellationToken,
                Render = render,
                Completion = new TaskCompletionSource<BitmapSource?>(
                    TaskCreationOptions.RunContinuationsAsynchronously)
            };

            using var registration = cancellationToken.Register(static state =>
            {
                var renderRequest = (PdfRenderRequest)state!;
                renderRequest.Completion.TrySetCanceled(renderRequest.CancellationToken);
            }, request);

            lock (_renderQueueLock)
            {
                if (Volatile.Read(ref _disposeState) != 0 || _renderQueueCts.IsCancellationRequested)
                {
                    request.Completion.TrySetCanceled(_renderQueueCts.Token);
                }
                else
                {
                    var queuePriority = ((int)priority * 1_000_000_000L) + request.Sequence;
                    _renderQueue.Enqueue(request, queuePriority);
                    _renderQueueSignal.Release();
                }
            }

            try
            {
                return await request.Completion.Task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }

        private async Task ProcessRenderQueueAsync()
        {
            while (!_renderQueueCts.IsCancellationRequested)
            {
                try
                {
                    await _renderQueueSignal.WaitAsync(_renderQueueCts.Token);
                }
                catch (OperationCanceledException)
                {
                    CancelPendingRequests();
                    return;
                }

                PdfRenderRequest? request = null;
                lock (_renderQueueLock)
                {
                    if (_renderQueue.Count > 0)
                    {
                        request = _renderQueue.Dequeue();
                    }
                }

                if (request == null)
                {
                    continue;
                }

                if (request.CancellationToken.IsCancellationRequested)
                {
                    request.Completion.TrySetCanceled(request.CancellationToken);
                    continue;
                }

                try
                {
                    request.Completion.TrySetResult(request.Render());
                }
                catch (Exception ex)
                {
                    request.Completion.TrySetException(ex);
                }
            }
        }

        private void CancelPendingRequests()
        {
            lock (_renderQueueLock)
            {
                while (_renderQueue.Count > 0)
                {
                    var request = _renderQueue.Dequeue();
                    request.Completion.TrySetCanceled(_renderQueueCts.Token);
                }
            }
        }

        private PdfDocument GetOrOpenDocument(string pdfPath)
        {
            lock (_cacheLock)
            {
                if (_documentCache.TryGetValue(pdfPath, out var cached))
                {
                    return cached;
                }

                try
                {
                    var doc = PdfDocument.Load(pdfPath);
                    _documentCache[pdfPath] = doc;
                    return doc;
                }
                catch (DllNotFoundException ex)
                {
                    throw new InvalidOperationException(
                        "無法載入 PDF 渲染引擎（pdfium.dll）。請確認已將 pdfium.dll 放到 exe 同目錄。",
                        ex);
                }
                catch (BadImageFormatException ex)
                {
                    throw new InvalidOperationException(
                        "PDF 渲染引擎架構不匹配（可能混用了 x86/x64 的 pdfium.dll）。",
                        ex);
                }
                catch (PdfException ex)
                {
                    var hint = ex.Error switch
                    {
                        PdfError.PasswordProtected => "PDF 已加密，需要密碼。",
                        PdfError.UnsupportedSecurityScheme => "PDF 使用了不支援的加密方案。",
                        PdfError.InvalidFormat => "PDF 格式無效或已損壞。",
                        PdfError.CannotOpenFile => "無法開啟 PDF 檔案（可能被佔用或許可權不足）。",
                        _ => $"PDFium 錯誤: {ex.Error}"
                    };

                    throw new InvalidOperationException($"開啟 PDF 失敗：{hint}", ex);
                }
            }
        }

        public void CloseDocument(string pdfPath)
        {
            lock (_cacheLock)
            {
                if (_documentCache.TryGetValue(pdfPath, out var doc))
                {
                    doc.Dispose();
                    _documentCache.Remove(pdfPath);
                }
            }
        }

        private static BitmapSource ConvertToBitmapSource(System.Drawing.Image image)
        {
            var bitmap = image as Bitmap;
            var ownsBitmap = false;
            if (bitmap == null || !IsDirectBitmapFormat(bitmap.PixelFormat))
            {
                bitmap = new Bitmap(image.Width, image.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                using var graphics = Graphics.FromImage(bitmap);
                graphics.DrawImage(image, 0, 0, image.Width, image.Height);
                ownsBitmap = true;
            }

            var bitmapData = bitmap.LockBits(
                new Rectangle(0, 0, bitmap.Width, bitmap.Height),
                ImageLockMode.ReadOnly,
                bitmap.PixelFormat);

            try
            {
                var bitmapSource = BitmapSource.Create(
                    bitmap.Width,
                    bitmap.Height,
                    96, 96,
                    bitmap.PixelFormat == System.Drawing.Imaging.PixelFormat.Format32bppPArgb
                        ? System.Windows.Media.PixelFormats.Pbgra32
                        : System.Windows.Media.PixelFormats.Bgra32,
                    null,
                    bitmapData.Scan0,
                    bitmapData.Stride * bitmap.Height,
                    bitmapData.Stride);

                bitmapSource.Freeze();
                return bitmapSource;
            }
            finally
            {
                bitmap.UnlockBits(bitmapData);
                if (ownsBitmap)
                {
                    bitmap.Dispose();
                }
            }
        }

        private static bool IsDirectBitmapFormat(System.Drawing.Imaging.PixelFormat pixelFormat)
        {
            return pixelFormat == System.Drawing.Imaging.PixelFormat.Format32bppArgb ||
                   pixelFormat == System.Drawing.Imaging.PixelFormat.Format32bppPArgb;
        }

        public void Dispose()
        {
            _ = DisposeAsync();
        }

        public ValueTask DisposeAsync()
        {
            lock (_disposeLock)
            {
                if (_disposeTask != null)
                {
                    return new ValueTask(_disposeTask);
                }

                Volatile.Write(ref _disposeState, 1);
                _renderQueueCts.Cancel();
                CancelPendingRequests();

                _disposeTask = Task.Run(CompleteDisposeAsync);
                return new ValueTask(_disposeTask);
            }
        }

        private async Task CompleteDisposeAsync()
        {
            try
            {
                await _renderWorker.ConfigureAwait(false);
            }
            catch
            {
            }

            lock (_cacheLock)
            {
                foreach (var doc in _documentCache.Values)
                {
                    try { doc.Dispose(); } catch { }
                }
                _documentCache.Clear();
            }

            _renderQueueCts.Dispose();
            _renderQueueSignal.Dispose();
        }
    }
}
