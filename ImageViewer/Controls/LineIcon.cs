using System;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace ImageViewer.Controls
{
    public sealed class LineIcon : FrameworkElement
    {
        private const double GridSize = 24.0;

        public static readonly DependencyProperty DataProperty =
            DependencyProperty.Register(nameof(Data), typeof(Geometry), typeof(LineIcon),
                new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty ForegroundProperty =
            TextElement.ForegroundProperty.AddOwner(typeof(LineIcon),
                new FrameworkPropertyMetadata(SystemColors.ControlTextBrush,
                    FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty FillProperty =
            DependencyProperty.Register(nameof(Fill), typeof(Brush), typeof(LineIcon),
                new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty StrokeThicknessProperty =
            DependencyProperty.Register(nameof(StrokeThickness), typeof(double), typeof(LineIcon),
                new FrameworkPropertyMetadata(1.75, FrameworkPropertyMetadataOptions.AffectsRender));

        static LineIcon()
        {
            WidthProperty.OverrideMetadata(typeof(LineIcon), new FrameworkPropertyMetadata(18.0));
            HeightProperty.OverrideMetadata(typeof(LineIcon), new FrameworkPropertyMetadata(18.0));
            IsHitTestVisibleProperty.OverrideMetadata(typeof(LineIcon), new UIPropertyMetadata(false));
        }

        public Geometry? Data
        {
            get => (Geometry?)GetValue(DataProperty);
            set => SetValue(DataProperty, value);
        }

        public Brush Foreground
        {
            get => (Brush)GetValue(ForegroundProperty);
            set => SetValue(ForegroundProperty, value);
        }

        public Brush? Fill
        {
            get => (Brush?)GetValue(FillProperty);
            set => SetValue(FillProperty, value);
        }

        public double StrokeThickness
        {
            get => (double)GetValue(StrokeThicknessProperty);
            set => SetValue(StrokeThicknessProperty, value);
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            var data = Data;
            if (data == null)
            {
                return;
            }

            var size = Math.Min(ActualWidth, ActualHeight);
            if (size <= 0)
            {
                return;
            }

            var scale = size / GridSize;
            var offsetX = (ActualWidth - size) / 2;
            var offsetY = (ActualHeight - size) / 2;

            var pen = new Pen(Foreground, StrokeThickness)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };

            drawingContext.PushTransform(new MatrixTransform(scale, 0, 0, scale, offsetX, offsetY));
            drawingContext.DrawGeometry(Fill, pen, data);
            drawingContext.Pop();
        }
    }
}
