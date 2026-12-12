using System;
using System.Windows.Media.Imaging;
using ImageViewer.Models;

namespace ImageViewer.Controls.Manga
{
    public static class MangaLayout
    {
        public const double DefaultHeightRatio = 1.4142;

        public const double MinHeightRatio = 0.05;

        public static double GetKnownHeightRatio(ImageInfo item)
        {
            if (item.OriginalWidth > 0 && item.OriginalHeight > 0)
            {
                return (double)item.OriginalHeight / item.OriginalWidth;
            }

            var ratio = GetBitmapHeightRatio(item.FullImage);
            if (ratio > 0)
            {
                return ratio;
            }

            return GetBitmapHeightRatio(item.Thumbnail);
        }

        public static double GetBitmapHeightRatio(BitmapSource? bitmap)
        {
            if (bitmap == null || bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0)
            {
                return 0;
            }

            return (double)bitmap.PixelHeight / bitmap.PixelWidth;
        }

        public static double ClampHeightRatio(double ratio)
        {
            return Math.Max(MinHeightRatio, ratio);
        }
    }
}
