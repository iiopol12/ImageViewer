using System;
using System.Collections.Generic;
using ImageViewer.Models;

namespace ImageViewer.Controls.Waterfall
{
    public enum TileCrop : byte
    {
        None,
        Tall,
        Wide
    }

    public readonly record struct TileRect(double X, double Y, double Width, double Height, TileCrop Crop)
    {
        public double Right => X + Width;
        public double Bottom => Y + Height;
        public double CenterX => X + Width / 2;
    }

    public sealed class WaterfallLayoutResult
    {
        public static readonly WaterfallLayoutResult Empty = new(Array.Empty<TileRect>(), 0, 0);

        public WaterfallLayoutResult(TileRect[] rects, double extentHeight, int columns)
        {
            Rects = rects;
            ExtentHeight = extentHeight;
            Columns = columns;
        }

        public TileRect[] Rects { get; }

        public double ExtentHeight { get; }

        public int Columns { get; }
    }

    public static class WaterfallLayout
    {
        public const double SidePadding = 16;
        public const double TopPadding = 12;
        public const double BottomPadding = 16;
        public const double Gap = 8;

        public const double MaxTallRatio = 2.5;

        public const double MinWideRatio = 0.4;

        public const double JustifiedRowRatio = 190.0 / 220.0;

        public const double JustifiedMinAspect = 0.5;
        public const double JustifiedMaxAspect = 3.0;

        public const double GridWidthRatio = 180.0 / 220.0;
        public const double GridAspect = 180.0 / 140.0;

        public const double MinItemSize = 120;
        public const double MaxItemSize = 360;
        public const double DefaultItemSize = 220;

        public static double ClampItemSize(double size)
        {
            if (double.IsNaN(size) || double.IsInfinity(size))
            {
                return DefaultItemSize;
            }

            return Math.Clamp(size, MinItemSize, MaxItemSize);
        }

        public static WaterfallLayoutResult Compute(
            IReadOnlyList<double> aspects,
            double width,
            WaterfallLayoutMode mode,
            double itemSize)
        {
            var count = aspects.Count;
            if (count == 0 || !(width > 0))
            {
                return WaterfallLayoutResult.Empty;
            }

            itemSize = ClampItemSize(itemSize);
            var inner = Math.Max(1, width - SidePadding * 2);

            return mode switch
            {
                WaterfallLayoutMode.Justified => ComputeJustified(aspects, inner, itemSize * JustifiedRowRatio),
                WaterfallLayoutMode.Grid => ComputeGrid(count, inner, itemSize * GridWidthRatio),
                _ => ComputeMasonry(aspects, inner, itemSize)
            };
        }

        private static double SanitizeAspect(double aspect)
        {
            return double.IsNaN(aspect) || double.IsInfinity(aspect) || aspect <= 0 ? 1.0 : aspect;
        }

        private static int ColumnsFor(double inner, double target)
        {
            return Math.Max(1, (int)Math.Floor((inner + Gap) / (target + Gap)));
        }

        private static WaterfallLayoutResult ComputeMasonry(IReadOnlyList<double> aspects, double inner, double columnTarget)
        {
            var columns = ColumnsFor(inner, columnTarget);
            var columnWidth = (inner - Gap * (columns - 1)) / columns;
            var heights = new double[columns];
            Array.Fill(heights, TopPadding);
            var rects = new TileRect[aspects.Count];

            for (var i = 0; i < rects.Length; i++)
            {
                var column = 0;
                for (var c = 1; c < columns; c++)
                {
                    if (heights[c] < heights[column] - 0.01)
                    {
                        column = c;
                    }
                }

                var height = columnWidth / SanitizeAspect(aspects[i]);
                var crop = TileCrop.None;
                if (height > columnWidth * MaxTallRatio)
                {
                    height = columnWidth * MaxTallRatio;
                    crop = TileCrop.Tall;
                }
                else if (height < columnWidth * MinWideRatio)
                {
                    height = columnWidth * MinWideRatio;
                    crop = TileCrop.Wide;
                }

                rects[i] = new TileRect(SidePadding + column * (columnWidth + Gap), heights[column], columnWidth, height, crop);
                heights[column] += height + Gap;
            }

            var bottom = TopPadding;
            foreach (var h in heights)
            {
                bottom = Math.Max(bottom, h);
            }

            return new WaterfallLayoutResult(rects, bottom - Gap + BottomPadding, columns);
        }

        private static WaterfallLayoutResult ComputeJustified(IReadOnlyList<double> aspects, double inner, double targetHeight)
        {
            var rects = new TileRect[aspects.Count];
            var y = TopPadding;
            var rowStart = 0;
            var sum = 0.0;

            void Flush(int endExclusive, double height)
            {
                var x = SidePadding;
                for (var j = rowStart; j < endExclusive; j++)
                {
                    var raw = SanitizeAspect(aspects[j]);
                    var a = Math.Clamp(raw, JustifiedMinAspect, JustifiedMaxAspect);
                    var crop = raw < JustifiedMinAspect ? TileCrop.Tall : raw > JustifiedMaxAspect ? TileCrop.Wide : TileCrop.None;
                    var w = a * height;
                    rects[j] = new TileRect(x, y, w, height, crop);
                    x += w + Gap;
                }

                y += height + Gap;
                rowStart = endExclusive;
                sum = 0;
            }

            for (var i = 0; i < rects.Length; i++)
            {
                sum += Math.Clamp(SanitizeAspect(aspects[i]), JustifiedMinAspect, JustifiedMaxAspect);
                var n = i - rowStart + 1;
                if (sum * targetHeight + Gap * (n - 1) >= inner)
                {
                    Flush(i + 1, (inner - Gap * (n - 1)) / sum);
                }
            }

            if (rowStart < rects.Length)
            {
                Flush(rects.Length, targetHeight);
            }

            return new WaterfallLayoutResult(rects, y - Gap + BottomPadding, 0);
        }

        private static WaterfallLayoutResult ComputeGrid(int count, double inner, double cellTarget)
        {
            var columns = ColumnsFor(inner, cellTarget);
            var cellWidth = (inner - Gap * (columns - 1)) / columns;
            var cellHeight = cellWidth / GridAspect;
            var rects = new TileRect[count];
            for (var i = 0; i < count; i++)
            {
                var row = i / columns;
                var column = i % columns;
                rects[i] = new TileRect(
                    SidePadding + column * (cellWidth + Gap),
                    TopPadding + row * (cellHeight + Gap),
                    cellWidth,
                    cellHeight,
                    TileCrop.None);
            }

            var rows = (count + columns - 1) / columns;
            return new WaterfallLayoutResult(rects, TopPadding + rows * (cellHeight + Gap) - Gap + BottomPadding, columns);
        }

        public static int FindVerticalNeighbor(IReadOnlyList<TileRect> rects, int index, int direction)
        {
            if (index < 0 || index >= rects.Count || direction == 0)
            {
                return -1;
            }

            var current = rects[index];
            var centerX = current.CenterX;
            var centerY = current.Y + current.Height / 2;
            var best = -1;
            var bestScore = double.MaxValue;

            for (var i = 0; i < rects.Count; i++)
            {
                if (i == index)
                {
                    continue;
                }

                var r = rects[i];
                double dy;
                if (direction > 0)
                {
                    if (r.Y < centerY)
                    {
                        continue;
                    }

                    dy = Math.Max(0, r.Y - current.Bottom);
                }
                else
                {
                    if (r.Bottom > centerY)
                    {
                        continue;
                    }

                    dy = Math.Max(0, current.Y - r.Bottom);
                }

                var dx = centerX < r.X ? r.X - centerX : centerX > r.Right ? centerX - r.Right : 0;
                var score = dx * 4 + dy;
                if (score < bestScore - 0.001)
                {
                    bestScore = score;
                    best = i;
                }
            }

            return best;
        }
    }
}
