using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using ImageViewer.Models;

namespace ImageViewer.Controls.Waterfall
{
    public sealed class WaterfallTile : Control
    {
        public static readonly DependencyProperty DisplaySourceProperty =
            DependencyProperty.Register(nameof(DisplaySource), typeof(ImageSource), typeof(WaterfallTile),
                new PropertyMetadata(null, OnDisplaySourceChanged));

        public static readonly DependencyProperty HasImageProperty =
            DependencyProperty.Register(nameof(HasImage), typeof(bool), typeof(WaterfallTile), new PropertyMetadata(false));

        public static readonly DependencyProperty IsTallCropProperty =
            DependencyProperty.Register(nameof(IsTallCrop), typeof(bool), typeof(WaterfallTile), new PropertyMetadata(false));

        public static readonly DependencyProperty LayoutModeProperty =
            DependencyProperty.Register(nameof(LayoutMode), typeof(WaterfallLayoutMode), typeof(WaterfallTile),
                new PropertyMetadata(WaterfallLayoutMode.Masonry));

        public static readonly DependencyProperty ShowFileNameProperty =
            DependencyProperty.Register(nameof(ShowFileName), typeof(bool), typeof(WaterfallTile), new PropertyMetadata(false));

        public static readonly DependencyProperty IsCursorProperty =
            DependencyProperty.Register(nameof(IsCursor), typeof(bool), typeof(WaterfallTile), new PropertyMetadata(false));

        public static readonly DependencyProperty MetaTextProperty =
            DependencyProperty.Register(nameof(MetaText), typeof(string), typeof(WaterfallTile), new PropertyMetadata(string.Empty));

        private ImageInfo? _item;
        private FrameworkElement? _photo;
        private FrameworkElement? _flash;
        private bool _assigning;

        public WaterfallTile()
        {
            Focusable = false;
            SnapsToDevicePixels = true;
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

        public bool IsTallCrop
        {
            get => (bool)GetValue(IsTallCropProperty);
            set => SetValue(IsTallCropProperty, value);
        }

        public WaterfallLayoutMode LayoutMode
        {
            get => (WaterfallLayoutMode)GetValue(LayoutModeProperty);
            set => SetValue(LayoutModeProperty, value);
        }

        public bool ShowFileName
        {
            get => (bool)GetValue(ShowFileNameProperty);
            set => SetValue(ShowFileNameProperty, value);
        }

        public bool IsCursor
        {
            get => (bool)GetValue(IsCursorProperty);
            set => SetValue(IsCursorProperty, value);
        }

        public string MetaText
        {
            get => (string)GetValue(MetaTextProperty);
            private set => SetValue(MetaTextProperty, value);
        }

        public int Index { get; private set; } = -1;

        public ImageInfo? Item => _item;

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            _photo = GetTemplateChild("PART_Photo") as FrameworkElement;
            _flash = GetTemplateChild("PART_Flash") as FrameworkElement;
        }

        internal void Assign(ImageInfo item, int index, TileCrop crop, WaterfallLayoutMode mode, bool showFileName)
        {
            Index = index;
            IsTallCrop = crop == TileCrop.Tall;
            LayoutMode = mode;
            ShowFileName = showFileName;

            if (ReferenceEquals(_item, item))
            {
                return;
            }

            Detach();
            _item = item;
            item.PropertyChanged += Item_PropertyChanged;
            DataContext = item;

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
            StopFlash();
        }

        internal void Clear()
        {
            Detach();
            DataContext = null;
            Index = -1;
            IsCursor = false;
            _assigning = true;
            try
            {
                DisplaySource = null;
            }
            finally
            {
                _assigning = false;
            }

            StopFlash();
        }

        private void Detach()
        {
            if (_item != null)
            {
                _item.PropertyChanged -= Item_PropertyChanged;
                _item = null;
            }
        }

        private void Item_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(ImageInfo.Thumbnail):
                case nameof(ImageInfo.WaterfallThumbnail):
                    UpdateDisplaySource();
                    UpdateMetaText();
                    break;
                case nameof(ImageInfo.OriginalWidth):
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

            var parts = _item.OriginalWidth > 0 && _item.OriginalHeight > 0 && _item.SourceKind != ImageSourceKind.PdfPage
                ? $"{_item.OriginalWidth} × {_item.OriginalHeight}"
                : string.Empty;
            if (_item.FileSize > 0)
            {
                parts = parts.Length > 0 ? $"{parts} · {_item.FileSizeFormatted}" : _item.FileSizeFormatted;
            }

            MetaText = parts;
        }

        private static void OnDisplaySourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var tile = (WaterfallTile)d;
            tile.HasImage = e.NewValue != null;
            if (tile._photo == null)
            {
                return;
            }

            if (!tile._assigning && e.OldValue == null && e.NewValue != null)
            {
                var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150));
                tile._photo.BeginAnimation(OpacityProperty, fade);
            }
            else
            {
                tile._photo.BeginAnimation(OpacityProperty, null);
                tile._photo.Opacity = 1;
            }
        }

        internal void Flash()
        {
            if (_flash == null)
            {
                ApplyTemplate();
                _flash = GetTemplateChild("PART_Flash") as FrameworkElement;
                if (_flash == null)
                {
                    return;
                }
            }

            var animation = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(1200) };
            animation.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(120))));
            animation.KeyFrames.Add(new LinearDoubleKeyFrame(0.25, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(420))));
            animation.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(720))));
            animation.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1200))));
            _flash.BeginAnimation(OpacityProperty, animation);
        }

        private void StopFlash()
        {
            if (_flash != null)
            {
                _flash.BeginAnimation(OpacityProperty, null);
                _flash.Opacity = 0;
            }
        }

        internal static double GetBitmapAspect(BitmapSource? bitmap)
        {
            if (bitmap == null || bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0)
            {
                return 0;
            }

            return (double)bitmap.PixelWidth / bitmap.PixelHeight;
        }
    }
}
