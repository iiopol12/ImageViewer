using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using ImageViewer.Models;

namespace ImageViewer.Controls.Manga
{
    public sealed class MangaPageView : Border
    {
        private readonly Grid _root = new();
        private readonly TextBlock _number;
        private readonly Image _image;
        private readonly Grid _slices;
        private readonly Border _selection;
        private ImageInfo? _item;

        public MangaPageView()
        {
            Focusable = false;
            SnapsToDevicePixels = true;
            Cursor = Cursors.Hand;
            SetResourceReference(BackgroundProperty, "BackgroundMediumBrush");

            _number = new TextBlock
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 28,
                FontWeight = FontWeights.SemiBold,
                Opacity = 0.35,
                IsHitTestVisible = false
            };
            _number.SetResourceReference(TextBlock.ForegroundProperty, "ForegroundDimBrush");

            _image = new Image
            {
                Stretch = Stretch.Uniform,
                IsHitTestVisible = false
            };
            RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);

            _slices = new Grid
            {
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };

            _selection = new Border
            {
                BorderThickness = new Thickness(3),
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };
            _selection.SetResourceReference(BorderBrushProperty, "PrimaryBrush");

            _root.Children.Add(_number);
            _root.Children.Add(_image);
            _root.Children.Add(_slices);
            _root.Children.Add(_selection);
            Child = _root;
        }

        public int Index { get; private set; } = -1;

        public ImageInfo? Item => _item;

        internal void Assign(ImageInfo item, int index)
        {
            Index = index;
            if (ReferenceEquals(_item, item))
            {
                return;
            }

            Detach();
            _item = item;
            Tag = item;
            item.PropertyChanged += Item_PropertyChanged;
            UpdateNumber();
            UpdateSelection();
            UpdateSource(animate: false);
        }

        internal void Clear()
        {
            Detach();
            Tag = null;
            Index = -1;
            _image.BeginAnimation(OpacityProperty, null);
            _image.Opacity = 1;
            _image.Source = null;
            ClearSlices();
            _selection.Visibility = Visibility.Collapsed;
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
                case nameof(ImageInfo.FullImage):
                case nameof(ImageInfo.MangaSlices):
                    UpdateSource(animate: true);
                    break;
                case nameof(ImageInfo.IsSelected):
                    UpdateSelection();
                    break;
                case nameof(ImageInfo.Number):
                    UpdateNumber();
                    break;
            }
        }

        private void UpdateNumber()
        {
            _number.Text = _item != null && _item.Number > 0 ? _item.Number.ToString() : string.Empty;
        }

        private void UpdateSelection()
        {
            _selection.Visibility = _item?.IsSelected == true ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateSource(bool animate)
        {
            var wasEmpty = _image.Source == null && _slices.Children.Count == 0;
            var slices = _item?.MangaSlices;
            FrameworkElement shown;
            bool hasImage;
            if (slices is { Count: > 0 })
            {
                _image.Source = null;
                _image.Visibility = Visibility.Collapsed;
                SetSlices(slices);
                shown = _slices;
                hasImage = true;
            }
            else
            {
                ClearSlices();
                _image.Visibility = Visibility.Visible;
                _image.Source = _item?.FullImage;
                shown = _image;
                hasImage = _image.Source != null;
            }

            _number.Visibility = hasImage ? Visibility.Collapsed : Visibility.Visible;

            if (animate && wasEmpty && hasImage)
            {
                shown.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
            }
            else
            {
                shown.BeginAnimation(OpacityProperty, null);
                shown.Opacity = 1;
            }
        }

        private void SetSlices(IReadOnlyList<BitmapSource> slices)
        {
            ClearSlices();
            _slices.Visibility = Visibility.Visible;
            for (var i = 0; i < slices.Count; i++)
            {
                var slice = slices[i];
                _slices.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Math.Max(1, slice.PixelHeight), GridUnitType.Star) });
                var image = new Image
                {
                    Source = slice,
                    Stretch = Stretch.Fill,
                    IsHitTestVisible = false
                };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                Grid.SetRow(image, i);
                _slices.Children.Add(image);
            }
        }

        private void ClearSlices()
        {
            if (_slices.Children.Count == 0 && _slices.RowDefinitions.Count == 0)
            {
                _slices.Visibility = Visibility.Collapsed;
                return;
            }

            _slices.Children.Clear();
            _slices.RowDefinitions.Clear();
            _slices.BeginAnimation(OpacityProperty, null);
            _slices.Opacity = 1;
            _slices.Visibility = Visibility.Collapsed;
        }
    }
}
