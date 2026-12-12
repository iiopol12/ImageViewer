using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using ImageViewer.Models;

namespace ImageViewer.Controls.Sidebar
{
    public sealed class SidebarTile : Control
    {
        public const double DefaultMaxHeightRatio = 1.25;

        public const double MinHeightRatio = 0.3;

        private const double PlaceholderAspect = 4.0 / 3.0;

        public static readonly DependencyProperty DisplaySourceProperty =
            DependencyProperty.Register(nameof(DisplaySource), typeof(ImageSource), typeof(SidebarTile),
                new PropertyMetadata(null, OnDisplaySourceChanged));

        public static readonly DependencyProperty HasImageProperty =
            DependencyProperty.Register(nameof(HasImage), typeof(bool), typeof(SidebarTile), new PropertyMetadata(false));

        public static readonly DependencyProperty MetaTextProperty =
            DependencyProperty.Register(nameof(MetaText), typeof(string), typeof(SidebarTile), new PropertyMetadata(string.Empty));

        public static readonly DependencyProperty IsListModeProperty =
            DependencyProperty.Register(nameof(IsListMode), typeof(bool), typeof(SidebarTile),
                new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure));

        public static readonly DependencyProperty MaxHeightRatioProperty =
            DependencyProperty.Register(nameof(MaxHeightRatio), typeof(double), typeof(SidebarTile),
                new FrameworkPropertyMetadata(DefaultMaxHeightRatio, FrameworkPropertyMetadataOptions.AffectsMeasure));

        public static readonly DependencyProperty ShowCurrentRingProperty =
            DependencyProperty.Register(nameof(ShowCurrentRing), typeof(bool), typeof(SidebarTile), new PropertyMetadata(true));

        private ImageInfo? _item;
        private bool _attached;
        private FrameworkElement? _photo;
        private bool _assigning;

        public SidebarTile()
        {
            Focusable = false;
            SnapsToDevicePixels = true;
            DataContextChanged += OnDataContextChanged;
            Loaded += (_, _) => Attach();
            Unloaded += (_, _) => Detach();
        }

        public ImageSource? DisplaySource
        {
            get => (ImageSource?)GetValue(DisplaySourceProperty);
            private set => SetValue(DisplaySourceProperty, value);
        }

        public bool HasImage
        {
            get => (bool)GetValue(HasImageProperty);
            private set => SetValue(HasImageProperty, value);
        }

        public string MetaText
        {
            get => (string)GetValue(MetaTextProperty);
            private set => SetValue(MetaTextProperty, value);
        }

        public bool IsListMode
        {
            get => (bool)GetValue(IsListModeProperty);
            set => SetValue(IsListModeProperty, value);
        }

        public double MaxHeightRatio
        {
            get => (double)GetValue(MaxHeightRatioProperty);
            set => SetValue(MaxHeightRatioProperty, value);
        }

        public bool ShowCurrentRing
        {
            get => (bool)GetValue(ShowCurrentRingProperty);
            set => SetValue(ShowCurrentRingProperty, value);
        }

        public ImageInfo? Item => _item;

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            _photo = GetTemplateChild("PART_Photo") as FrameworkElement;
        }

        protected override Size MeasureOverride(Size constraint)
        {
            if (IsListMode)
            {
                return base.MeasureOverride(constraint);
            }

            var width = double.IsInfinity(constraint.Width) || constraint.Width <= 0 ? 196 : constraint.Width;
            var height = Math.Clamp(width / GetAspect(), width * MinHeightRatio, width * Math.Max(MinHeightRatio, MaxHeightRatio));
            height = Math.Round(height);
            var size = new Size(width, height);
            base.MeasureOverride(size);
            return size;
        }

        private double GetAspect()
        {
            if (_item != null && _item.OriginalWidth > 0 && _item.OriginalHeight > 0)
            {
                return (double)_item.OriginalWidth / _item.OriginalHeight;
            }

            if (DisplaySource is BitmapSource bitmap && bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0)
            {
                return (double)bitmap.PixelWidth / bitmap.PixelHeight;
            }

            if (_item != null && _item.Width > 0 && _item.Height > 0)
            {
                return (double)_item.Width / _item.Height;
            }

            return PlaceholderAspect;
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            Detach();
            _item = e.NewValue as ImageInfo;
            if (IsLoaded)
            {
                Attach();
            }

            _assigning = true;
            try
            {
                UpdateDisplaySource();
            }
            finally
            {
                _assigning = false;
            }

            UpdateMetaText();
            InvalidateMeasure();
        }

        private void Attach()
        {
            if (_attached || _item == null)
            {
                return;
            }

            _item.PropertyChanged += Item_PropertyChanged;
            _attached = true;

            UpdateDisplaySource();
            UpdateMetaText();
            InvalidateMeasure();
        }

        private void Detach()
        {
            if (_attached && _item != null)
            {
                _item.PropertyChanged -= Item_PropertyChanged;
            }

            _attached = false;
        }

        private void Item_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(ImageInfo.Thumbnail):
                case nameof(ImageInfo.WaterfallThumbnail):
                    UpdateDisplaySource();
                    UpdateMetaText();
                    InvalidateMeasure();
                    break;
                case nameof(ImageInfo.OriginalWidth):
                case nameof(ImageInfo.OriginalHeight):
                    UpdateMetaText();
                    InvalidateMeasure();
                    break;
                case nameof(ImageInfo.FileSize):
                    UpdateMetaText();
                    break;
            }
        }

        private void UpdateDisplaySource()
        {
            DisplaySource = (ImageSource?)_item?.WaterfallThumbnail ?? _item?.Thumbnail;
        }

        private void UpdateMetaText()
        {
            if (_item == null)
            {
                MetaText = string.Empty;
                return;
            }

            var text = _item.OriginalWidth > 0 && _item.OriginalHeight > 0 && _item.SourceKind != ImageSourceKind.PdfPage
                ? $"{_item.OriginalWidth} × {_item.OriginalHeight}"
                : string.Empty;
            if (_item.FileSize > 0)
            {
                text = text.Length > 0 ? $"{text} · {_item.FileSizeFormatted}" : _item.FileSizeFormatted;
            }

            MetaText = text;
        }

        private static void OnDisplaySourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var tile = (SidebarTile)d;
            tile.HasImage = e.NewValue != null;
            if (tile._photo == null)
            {
                return;
            }

            if (!tile._assigning && e.OldValue == null && e.NewValue != null)
            {
                tile._photo.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
            }
            else
            {
                tile._photo.BeginAnimation(OpacityProperty, null);
                tile._photo.Opacity = 1;
            }
        }
    }
}
