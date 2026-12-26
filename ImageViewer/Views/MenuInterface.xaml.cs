using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Win32;
using ImageViewer.Helpers;
using ImageViewer.Models;
using ImageViewer.Services;
using ImageViewer.ViewModels;
using Path = System.IO.Path;

namespace ImageViewer.Views
{
    public partial class MenuInterface : Window
    {
        private readonly AppSettings _settings;
        private readonly ImageService _imageService = new();
        private readonly UpdateService _updateService = new();
        private CancellationTokenSource? _favoritesCts;
        private CancellationTokenSource? _updateCts;
        private UpdateInfo? _latestUpdate;

        public string WebsiteUrl = "https://github.com/iiopol12/ImageViewer";

        public string AppVersion { get; } = UpdateService.GetCurrentVersion().ToString(3);

        public ObservableCollection<AssociationOption> AssociationOptions { get; } = new();
        public ObservableCollection<AssociationOption> AssociationNormalOptions { get; } = new();
        public ObservableCollection<AssociationOption> AssociationRawOptions { get; } = new();
        public ObservableCollection<FavoriteItem> FavoriteImageItems { get; } = new();
        public ObservableCollection<FavoriteFolderItem> FavoriteFolderItems { get; } = new();
        public ObservableCollection<FavoriteItem> FavoriteFolderImageItems { get; } = new();

        private FavoriteSortOption _favoriteImageSort = FavoriteSortOption.AddedAtDesc;
        private FavoriteSortOption _favoriteFolderSort = FavoriteSortOption.AddedAtDesc;
        private FavoriteFolderItem? _selectedFavoriteFolder;

        private static readonly HashSet<string> RawExtensionSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".dng", ".cr2", ".cr3", ".nef", ".arw", ".raf", ".rw2", ".orf", ".pef", ".srw"
        };

        public MenuInterface(AppSettings settings)
        {
            InitializeComponent();
            _settings = settings;

            DataContext = this;

            ConfigureMangaKeyboardScrollStepBounds();
            LoadSettings();
            LinkSegments();
            InitializeAssociationOptions();
            ShowSection("General");

            IntervalSlider.ValueChanged += (s, e) => IntervalText.Text = ((int)e.NewValue).ToString();
            PreloadSlider.ValueChanged += (s, e) => PreloadText.Text = ((int)e.NewValue).ToString();
            ThumbnailSlider.ValueChanged += (s, e) => ThumbnailText.Text = ((int)e.NewValue).ToString();
            MangaGapSlider.ValueChanged += (s, e) => MangaGapText.Text = ((int)e.NewValue).ToString();
            MangaPageWidthSlider.ValueChanged += (s, e) => MangaPageWidthText.Text = FormatMangaPageWidth((int)e.NewValue);
            SmoothScrollSpeedSlider.ValueChanged += (s, e) => SmoothScrollSpeedText.Text = ((int)e.NewValue).ToString();
            WaterfallItemSizeSlider.ValueChanged += (s, e) => WaterfallItemSizeText.Text = ((int)e.NewValue).ToString();
            SharpenStrengthSlider.ValueChanged += (s, e) =>
            {
                SharpenStrengthText.Text = $"{(int)e.NewValue}%";
                UpdateSharpenPreviewStrength();
            };
            MangaKeyboardScrollStepSlider.ValueChanged += MangaKeyboardScrollStepSlider_ValueChanged;
            MangaKeyboardScrollStepTextBox.LostKeyboardFocus += MangaKeyboardScrollStepTextBox_LostKeyboardFocus;
            MangaKeyboardScrollStepTextBox.PreviewKeyDown += MangaKeyboardScrollStepTextBox_PreviewKeyDown;
            MangaAutoScrollSpeedSlider.ValueChanged += MangaAutoScrollSpeedSlider_ValueChanged;
            MangaAutoScrollSpeedTextBox.LostKeyboardFocus += MangaAutoScrollSpeedTextBox_LostKeyboardFocus;
            MangaAutoScrollSpeedTextBox.PreviewKeyDown += MangaAutoScrollSpeedTextBox_PreviewKeyDown;
            MangaDecodeSlider.ValueChanged += (s, e) => MangaDecodeText.Text = ((int)e.NewValue).ToString();

            ShowFavoriteFoldersTab();
            _initializing = false;
        }

        private static string FormatMangaPageWidth(int percent)
        {
            return percent >= 100
                ? $"100% · {Application.Current.TryFindResource("Settings_MangaPageWidthFit") as string ?? "Fit"}"
                : $"{percent}%";
        }

        private void ConfigureMangaKeyboardScrollStepBounds()
        {
            var maxDimension = Math.Max(SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
            MangaKeyboardScrollStepSlider.Maximum = Math.Max(800, Math.Round(maxDimension));
        }

        private enum MenuPage
        {
            Settings,
            Favorites,
            Associations
        }

        private MenuPage _currentPage = MenuPage.Settings;
        private string _currentSection = "General";
        private bool _initializing = true;

        private static readonly (string Key, string TitleKey)[] SectionDefinitions =
        {
            ("General", "Nav_General"),
            ("Display", "Nav_Display"),
            ("Browse", "Nav_Browse"),
            ("Manga", "Nav_Manga"),
            ("Slideshow", "Nav_Slideshow"),
            ("Performance", "Nav_Performance"),
            ("Filter", "Nav_Filter"),
            ("Share", "Nav_Share"),
            ("About", "Nav_About")
        };

        private IEnumerable<FrameworkElement> SectionPanels() =>
            SettingsSectionsHost.Children.OfType<FrameworkElement>();

        private void ShowPage(MenuPage page)
        {
            if (SettingsPage == null || FavoritesPage == null || AssociationsPage == null)
            {
                return;
            }

            _currentPage = page;
            SettingsPage.Visibility = page == MenuPage.Settings ? Visibility.Visible : Visibility.Collapsed;
            FavoritesPage.Visibility = page == MenuPage.Favorites ? Visibility.Visible : Visibility.Collapsed;
            AssociationsPage.Visibility = page == MenuPage.Associations ? Visibility.Visible : Visibility.Collapsed;
            PageHeader.Visibility = page == MenuPage.Settings ? Visibility.Visible : Visibility.Collapsed;

            UpdateNavSelection();
            UpdatePageTitle();
        }

        private void ShowSection(string key)
        {
            _currentSection = key;
            foreach (var panel in SectionPanels())
            {
                panel.Visibility = Equals(panel.Tag, key) ? Visibility.Visible : Visibility.Collapsed;
            }

            SettingsScroll?.ScrollToTop();
            ShowPage(MenuPage.Settings);
        }

        private void MangaSmoothScrollLink_Click(object sender, RoutedEventArgs e)
        {
            ShowSection("Browse");
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                SmoothScrollRowHighlight.BringIntoView();

                var accent = Application.Current.TryFindResource("AccentColor") is Color color
                    ? color
                    : Color.FromRgb(0x3B, 0x82, 0xF6);
                var brush = new SolidColorBrush(Color.FromArgb(0, accent.R, accent.G, accent.B));
                SmoothScrollRowHighlight.Background = brush;
                var flash = new System.Windows.Media.Animation.ColorAnimationUsingKeyFrames
                {
                    Duration = TimeSpan.FromMilliseconds(1600)
                };
                var on = Color.FromArgb(0x40, accent.R, accent.G, accent.B);
                var off = Color.FromArgb(0, accent.R, accent.G, accent.B);
                flash.KeyFrames.Add(new System.Windows.Media.Animation.LinearColorKeyFrame(on, TimeSpan.FromMilliseconds(150)));
                flash.KeyFrames.Add(new System.Windows.Media.Animation.LinearColorKeyFrame(on, TimeSpan.FromMilliseconds(700)));
                flash.KeyFrames.Add(new System.Windows.Media.Animation.LinearColorKeyFrame(off, TimeSpan.FromMilliseconds(1600)));
                brush.BeginAnimation(SolidColorBrush.ColorProperty, flash);
            }));
        }

        private void UpdateNavSelection()
        {
            var key = _currentPage switch
            {
                MenuPage.Favorites => "Favorites",
                MenuPage.Associations => "Associations",
                _ => _currentSection
            };

            foreach (var nav in new[] { NavGeneral, NavDisplay, NavBrowse, NavManga, NavSlideshow, NavPerformance,
                                        NavFilter, NavShare, NavAbout, NavFavorites, NavAssociations })
            {
                nav.IsChecked = Equals(nav.Tag, key);
            }
        }

        private void UpdatePageTitle()
        {
            string titleKey;
            switch (_currentPage)
            {
                case MenuPage.Favorites:
                    titleKey = "Nav_FavoriteFolders";
                    PageSubtitleText.SetResourceReference(TextBlock.TextProperty, "Favorites_PageHint");
                    PageSubtitleText.Visibility = Visibility.Visible;
                    break;
                case MenuPage.Associations:
                    titleKey = "Nav_FileAssociations";
                    PageSubtitleText.SetResourceReference(TextBlock.TextProperty, "Associations_Subtitle");
                    PageSubtitleText.Visibility = Visibility.Visible;
                    break;
                default:
                    titleKey = SectionDefinitions.FirstOrDefault(s => s.Key == _currentSection).TitleKey ?? "Nav_General";
                    PageSubtitleText.Visibility = Visibility.Collapsed;
                    break;
            }

            PageTitleText.SetResourceReference(TextBlock.TextProperty, titleKey);
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            SaveButton_Click(sender, e);
        }

        private void WindowContent_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            WindowContent.Clip = new RectangleGeometry(new Rect(e.NewSize), 7, 7);
        }

        private void Banner_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is FrameworkElement element)
            {
                element.Clip = new RectangleGeometry(new Rect(e.NewSize), 12, 12);
            }
        }

        private void DragArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try
                {
                    DragMove();
                }
                catch (InvalidOperationException)
                {
                }
            }
        }

        private void NavItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: string key })
            {
                return;
            }

            switch (key)
            {
                case "Favorites":
                    OpenFavoritesPage();
                    break;
                case "Associations":
                    ShowPage(MenuPage.Associations);
                    break;
                default:
                    ShowSection(key);
                    break;
            }
        }

        public void OpenFavoritesPage()
        {
            ShowPage(MenuPage.Favorites);
            ShowFavoriteFoldersTab();
            _ = RefreshFavoritesAsync();
        }

        private void SettingsSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            RunSettingsSearch(SettingsSearchBox.Text);
        }

        private void SettingsSearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && SettingsSearchBox.Text.Length > 0)
            {
                SettingsSearchBox.Clear();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                RunSettingsSearch(SettingsSearchBox.Text);
                e.Handled = true;
            }
        }

        private void RunSettingsSearch(string? text)
        {
            var query = text?.Trim();
            if (string.IsNullOrEmpty(query))
            {
                return;
            }

            foreach (var (key, titleKey) in SectionDefinitions)
            {
                if (LanguageManager.GetString(titleKey).Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    ShowSection(key);
                    return;
                }
            }

            if (LanguageManager.GetString("Nav_FavoriteFolders").Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                OpenFavoritesPage();
                return;
            }

            if (LanguageManager.GetString("Nav_FileAssociations").Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                ShowPage(MenuPage.Associations);
                return;
            }

            foreach (var panel in SectionPanels())
            {
                var match = FindTextMatch(panel, query);
                if (match == null)
                {
                    continue;
                }

                ShowSection((string)panel.Tag);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    var row = FindRowContainer(match);
                    row.BringIntoView();
                }), DispatcherPriority.Loaded);
                return;
            }
        }

        private static TextBlock? FindTextMatch(DependencyObject root, string query)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(root))
            {
                if (child is UIElement { Visibility: not Visibility.Visible })
                {
                    continue;
                }

                if (child is TextBlock textBlock && textBlock.Text.Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    return textBlock;
                }

                if (child is DependencyObject dependencyObject && FindTextMatch(dependencyObject, query) is { } found)
                {
                    return found;
                }
            }

            return null;
        }

        private static FrameworkElement FindRowContainer(FrameworkElement element)
        {
            DependencyObject? current = element;
            while (current != null)
            {
                if (current is DockPanel row)
                {
                    return row;
                }

                current = LogicalTreeHelper.GetParent(current);
            }

            return element;
        }

        private static void LinkSegment(Panel segment, ComboBox combo, Action<object?>? onUserChanged = null)
        {
            var radios = segment.Children.OfType<RadioButton>().ToList();
            var syncing = false;

            void SyncFromCombo()
            {
                var tag = (combo.SelectedItem as ComboBoxItem)?.Tag;
                syncing = true;
                foreach (var radio in radios)
                {
                    radio.IsChecked = Equals(radio.Tag, tag);
                }
                syncing = false;
            }

            foreach (var radio in radios)
            {
                radio.Checked += (_, _) =>
                {
                    if (syncing)
                    {
                        return;
                    }

                    foreach (ComboBoxItem item in combo.Items)
                    {
                        if (Equals(item.Tag, radio.Tag))
                        {
                            combo.SelectedItem = item;
                            break;
                        }
                    }

                    onUserChanged?.Invoke(radio.Tag);
                };
            }

            combo.SelectionChanged += (_, _) => SyncFromCombo();
            SyncFromCombo();
        }

        private void LinkSegments()
        {
            LinkSegment(ThemeSwatchPanel, ThemeComboBox, tag =>
            {
                if (!_initializing && tag is AppTheme theme)
                {
                    ThemeManager.Apply(theme);
                }
            });
            LinkSegment(ViewModeSegment, ViewModeComboBox);
            LinkSegment(SharpenScopeSegment, SharpenScopeComboBox);
            LinkSegment(WaterfallLayoutSegment, WaterfallLayoutComboBox);
            LinkSegment(FavoriteSortSegment, FavoriteFolderSortComboBox);
        }

        private BitmapSource? _sharpenPreviewSource;
        private BitmapSource? _sharpenSampleBitmap;
        private Effects.SharpenEffect? _sharpenPreviewEffect;
        private double _sharpenPreviewSplit = 0.5;
        private double _sharpenPreviewZoom = 2.0;
        private bool _isDraggingSharpenSplit;

        public void SetSharpenPreviewSource(BitmapSource? source)
        {
            _sharpenPreviewSource = source;
            UpdateSharpenPreviewImage();
        }

        private void SharpenPreviewHost_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            SharpenPreviewHost.Clip = new RectangleGeometry(new Rect(e.NewSize), 6, 6);
            UpdateSharpenPreviewImage();
        }

        private void SharpenPreviewZoom_Checked(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: string tag } &&
                double.TryParse(tag, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var zoom))
            {
                _sharpenPreviewZoom = zoom;
                UpdateSharpenPreviewImage();
            }
        }

        private void SharpenPreviewHost_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _isDraggingSharpenSplit = SharpenPreviewHost.CaptureMouse();
            UpdateSharpenSplitFromMouse(e);
            e.Handled = true;
        }

        private void SharpenPreviewHost_MouseMove(object sender, MouseEventArgs e)
        {
            if (_isDraggingSharpenSplit && e.LeftButton == MouseButtonState.Pressed)
            {
                UpdateSharpenSplitFromMouse(e);
            }
        }

        private void SharpenPreviewHost_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_isDraggingSharpenSplit)
            {
                _isDraggingSharpenSplit = false;
                SharpenPreviewHost.ReleaseMouseCapture();
            }
        }

        private void UpdateSharpenSplitFromMouse(MouseEventArgs e)
        {
            var width = SharpenPreviewHost.ActualWidth;
            if (width <= 0)
            {
                return;
            }

            _sharpenPreviewSplit = Math.Clamp(e.GetPosition(SharpenPreviewHost).X / width, 0.0, 1.0);
            UpdateSharpenSplit();
        }

        private void UpdateSharpenSplit()
        {
            var width = SharpenPreviewHost.ActualWidth;
            var height = SharpenPreviewHost.ActualHeight;
            if (width <= 0 || height <= 0)
            {
                return;
            }

            var x = Math.Round(width * _sharpenPreviewSplit);
            SharpenPreviewSharpenedLayer.Clip = new RectangleGeometry(new Rect(x, 0, Math.Max(0, width - x), height));
            SharpenPreviewDivider.Margin = new Thickness(x - 1, 0, 0, 0);
            SharpenPreviewGrip.Margin = new Thickness(x - 16, 0, 0, 0);
        }

        private void UpdateSharpenPreviewImage()
        {
            if (SharpenPreviewPanel == null)
            {
                return;
            }

            if (!Effects.SharpenEffect.IsAvailable)
            {
                SharpenPreviewPanel.Visibility = Visibility.Collapsed;
                return;
            }

            var width = SharpenPreviewHost.ActualWidth;
            var height = SharpenPreviewHost.ActualHeight;
            if (width <= 0 || height <= 0)
            {
                return;
            }

            var source = _sharpenPreviewSource;
            if (source == null || source.PixelWidth <= 0 || source.PixelHeight <= 0)
            {
                source = _sharpenSampleBitmap ??= CreateSharpenSampleBitmap();
            }

            var dpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            var zoom = _sharpenPreviewZoom;
            var cropWidth = (int)Math.Min(source.PixelWidth, Math.Ceiling(width * dpiScale / zoom));
            var cropHeight = (int)Math.Min(source.PixelHeight, Math.Ceiling(height * dpiScale / zoom));
            if (cropWidth <= 0 || cropHeight <= 0)
            {
                return;
            }

            BitmapSource cropped;
            try
            {
                var rect = new Int32Rect((source.PixelWidth - cropWidth) / 2, (source.PixelHeight - cropHeight) / 2, cropWidth, cropHeight);
                var crop = new CroppedBitmap(source, rect);
                crop.Freeze();
                cropped = crop;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SharpenPreview] crop failed: {ex.Message}");
                return;
            }

            var displayWidth = cropWidth * zoom / dpiScale;
            var displayHeight = cropHeight * zoom / dpiScale;
            foreach (var image in new[] { SharpenPreviewOriginalImage, SharpenPreviewSharpenedImage })
            {
                image.Source = cropped;
                image.Width = displayWidth;
                image.Height = displayHeight;
            }

            _sharpenPreviewEffect ??= Effects.SharpenEffect.TryCreate(SharpenStrengthSlider.Value / 100.0);
            if (_sharpenPreviewEffect != null)
            {
                _sharpenPreviewEffect.Strength = SharpenStrengthSlider.Value / 100.0;
                _sharpenPreviewEffect.Radius = zoom;
                SharpenPreviewSharpenedImage.Effect = _sharpenPreviewEffect;
            }

            UpdateSharpenSplit();
        }

        private void UpdateSharpenPreviewStrength()
        {
            if (_sharpenPreviewEffect != null)
            {
                _sharpenPreviewEffect.Strength = SharpenStrengthSlider.Value / 100.0;
            }
        }

        private static BitmapSource CreateSharpenSampleBitmap()
        {
            const int width = 720;
            const int height = 200;
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xE9, 0xE4, 0xD8)), null, new Rect(0, 0, width, height));
                var ink = new SolidColorBrush(Color.FromRgb(0x2B, 0x2B, 0x2B));
                var thick = new Pen(ink, 3);
                var thin = new Pen(ink, 1.2);
                var medium = new Pen(ink, 2);

                var curve = new StreamGeometry();
                using (var ctx = curve.Open())
                {
                    ctx.BeginFigure(new Point(40, 170), false, false);
                    ctx.BezierTo(new Point(130, 50), new Point(240, 40), new Point(330, 105), true, true);
                    ctx.BezierTo(new Point(420, 170), new Point(540, 170), new Point(680, 50), true, true);
                }
                curve.Freeze();
                dc.DrawGeometry(null, thick, curve);

                for (var i = 0; i < 8; i++)
                {
                    dc.DrawLine(thin, new Point(30 + i * 18, 24), new Point(100 + i * 18, 94));
                }

                dc.DrawEllipse(null, medium, new Point(290, 82), 38, 38);
                dc.DrawEllipse(null, thin, new Point(290, 82), 24, 24);
                dc.DrawEllipse(null, thin, new Point(290, 82), 10, 10);

                for (var i = 0; i < 6; i++)
                {
                    dc.DrawLine(medium, new Point(390, 30 + i * 11), new Point(430 + (i % 3) * 12, 30 + i * 11));
                }

                var triangle = new StreamGeometry();
                using (var ctx = triangle.Open())
                {
                    ctx.BeginFigure(new Point(500, 140), false, true);
                    ctx.LineTo(new Point(545, 70), true, false);
                    ctx.LineTo(new Point(590, 140), true, false);
                }
                triangle.Freeze();
                dc.DrawGeometry(null, medium, triangle);

                for (var row = 0; row < 4; row++)
                {
                    for (var col = 0; col < 4; col++)
                    {
                        dc.DrawEllipse(ink, null, new Point(620 + col * 12, 30 + row * 12), 1.6, 1.6);
                    }
                }

                var text = new FormattedText("Sharpen 銳化 ABC 123", System.Globalization.CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight, new Typeface("Segoe UI"), 15, ink, 1.0);
                dc.DrawText(text, new Point(380, 150));
            }

            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return bitmap;
        }

        private void FavoriteCover_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is FrameworkElement element)
            {
                element.Clip = new RectangleGeometry(new Rect(e.NewSize), 6, 6);
            }
        }

        private void FavoriteCover_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: FavoriteFolderItem folder })
            {
                ShowFavoriteFolderImages(folder);
            }
        }

        private void LoadSharpenSettings()
        {
            SharpenCheckBox.IsChecked = _settings.SharpenEnabled;
            SharpenStrengthSlider.Value = Math.Clamp(Math.Round(_settings.SharpenStrength * 100), 0, 100);
            SharpenStrengthText.Text = $"{(int)SharpenStrengthSlider.Value}%";
            foreach (ComboBoxItem item in SharpenScopeComboBox.Items)
            {
                if (item.Tag is SharpenScope scope && scope == _settings.SharpenScope)
                {
                    SharpenScopeComboBox.SelectedItem = item;
                    break;
                }
            }

            if (!Effects.SharpenEffect.IsAvailable)
            {
                SharpenCheckBox.IsEnabled = false;
                SharpenStrengthSlider.IsEnabled = false;
                SharpenScopeComboBox.IsEnabled = false;
                SharpenHintText.SetResourceReference(TextBlock.TextProperty, "Settings_SharpenUnavailable");
            }
        }

        private void SaveSharpenSettings()
        {
            if (!Effects.SharpenEffect.IsAvailable)
            {
                return;
            }

            _settings.SharpenEnabled = SharpenCheckBox.IsChecked == true;
            _settings.SharpenStrength = SharpenStrengthSlider.Value / 100.0;
            if (SharpenScopeComboBox.SelectedItem is ComboBoxItem item && item.Tag is SharpenScope scope)
            {
                _settings.SharpenScope = scope;
            }
        }

        private void LoadSettings()
        {
            foreach (ComboBoxItem item in ViewModeComboBox.Items)
            {
                if (item.Tag is ViewMode mode && mode == _settings.DefaultViewMode)
                {
                    ViewModeComboBox.SelectedItem = item;
                    break;
                }
            }

            foreach (ComboBoxItem item in ThemeComboBox.Items)
            {
                if (item.Tag is AppTheme theme && theme == _settings.Theme)
                {
                    ThemeComboBox.SelectedItem = item;
                    break;
                }
            }

            foreach (ComboBoxItem item in ScrollWheelComboBox.Items)
            {
                if (item.Tag is ScrollWheelBehavior behavior && behavior == _settings.ScrollWheelBehavior)
                {
                    ScrollWheelComboBox.SelectedItem = item;
                    break;
                }
            }

            SmoothScrollCheckBox.IsChecked = _settings.SmoothScrollEnabled;
            SmoothScrollSpeedSlider.Value = Math.Clamp(_settings.SmoothScrollDurationMs, 60, 400);
            SmoothScrollSpeedText.Text = ((int)SmoothScrollSpeedSlider.Value).ToString();
            foreach (ComboBoxItem item in SmoothScrollModeComboBox.Items)
            {
                if (item.Tag is SmoothScrollMode smoothMode && smoothMode == _settings.SmoothScrollMode)
                {
                    SmoothScrollModeComboBox.SelectedItem = item;
                    break;
                }
            }

            foreach (ComboBoxItem item in WaterfallLayoutComboBox.Items)
            {
                if (item.Tag is WaterfallLayoutMode layoutMode && layoutMode == _settings.WaterfallLayout)
                {
                    WaterfallLayoutComboBox.SelectedItem = item;
                    break;
                }
            }

            WaterfallItemSizeSlider.Value = Controls.Waterfall.WaterfallLayout.ClampItemSize(_settings.WaterfallItemSize);
            WaterfallItemSizeText.Text = ((int)WaterfallItemSizeSlider.Value).ToString();
            WaterfallShowFileNameCheckBox.IsChecked = _settings.WaterfallShowFileName;

            LoadSharpenSettings();

            foreach (ComboBoxItem item in MapProviderComboBox.Items)
            {
                if (item.Tag is MapProvider provider && provider == _settings.MapProvider)
                {
                    MapProviderComboBox.SelectedItem = item;
                    break;
                }
            }

            foreach (ComboBoxItem item in SingleBarLayoutComboBox.Items)
            {
                if (item.Tag is SingleDoubleBarLayout layout && layout == _settings.SingleModeBarLayout)
                {
                    SingleBarLayoutComboBox.SelectedItem = item;
                    break;
                }
            }

            foreach (ComboBoxItem item in DoubleBarLayoutComboBox.Items)
            {
                if (item.Tag is SingleDoubleBarLayout layout && layout == _settings.DoublePageBarLayout)
                {
                    DoubleBarLayoutComboBox.SelectedItem = item;
                    break;
                }
            }

            IntervalSlider.Value = _settings.SlideshowInterval;
            IntervalText.Text = _settings.SlideshowInterval.ToString();
            ShuffleSlideshowCheckBox.IsChecked = _settings.SlideshowShuffle;

            PreloadSlider.Value = _settings.PreloadCount;
            PreloadText.Text = _settings.PreloadCount.ToString();
            ThumbnailSlider.Value = _settings.ThumbnailSize;
            ThumbnailText.Text = _settings.ThumbnailSize.ToString();
            MangaGapSlider.Value = _settings.MangaGap;
            MangaGapText.Text = ((int)_settings.MangaGap).ToString();
            MangaPageWidthSlider.Value = Math.Clamp(_settings.MangaPageWidthPercent, 50, 100);
            MangaPageWidthText.Text = FormatMangaPageWidth((int)MangaPageWidthSlider.Value);
            MangaKeyboardScrollStepSlider.Value = Math.Clamp(
                _settings.MangaKeyboardScrollStep,
                MangaKeyboardScrollStepSlider.Minimum,
                MangaKeyboardScrollStepSlider.Maximum);
            MangaKeyboardScrollStepTextBox.Text = ((int)MangaKeyboardScrollStepSlider.Value).ToString();
            MangaAutoScrollSpeedSlider.Value = Math.Clamp(
                _settings.MangaAutoScrollSpeed,
                MangaAutoScrollSpeedSlider.Minimum,
                MangaAutoScrollSpeedSlider.Maximum);
            MangaAutoScrollSpeedTextBox.Text = ((int)MangaAutoScrollSpeedSlider.Value).ToString();
            MangaDecodeSlider.Value = _settings.MangaDecodeWidth;
            MangaDecodeText.Text = _settings.MangaDecodeWidth.ToString();

            foreach (ComboBoxItem item in ArchiveStrategyComboBox.Items)
            {
                if (item.Tag is ArchiveLoadStrategy strategy && strategy == _settings.ArchiveLoadStrategy)
                {
                    ArchiveStrategyComboBox.SelectedItem = item;
                    break;
                }
            }

            EnableFiltersCheckBox.IsChecked = _settings.FiltersEnabled;
            SizeFilterCheckBox.IsChecked = _settings.SizeFilterEnabled;
            MinWidthTextBox.Text = _settings.MinWidth.ToString();
            MinHeightTextBox.Text = _settings.MinHeight.ToString();
            MaxWidthTextBox.Text = _settings.MaxWidth.ToString();
            MaxHeightTextBox.Text = _settings.MaxHeight.ToString();
            FileSizeFilterCheckBox.IsChecked = _settings.FileSizeFilterEnabled;
            MinFileSizeTextBox.Text = _settings.MinFileSizeKB.ToString();
            MaxFileSizeTextBox.Text = _settings.MaxFileSizeMB.ToString();

            RememberPositionCheckBox.IsChecked = _settings.RememberWindowPosition;
            RememberReadingCheckBox.IsChecked = _settings.RememberReadingPosition;
            FreezeDuringResizeCheckBox.IsChecked = _settings.FreezeDuringResize;
            ShowStatusBarCheckBox.IsChecked = _settings.ShowStatusBar;

            ScanSubfoldersCheckBox.IsChecked = _settings.ScanSubfoldersEnabled;
            foreach (ComboBoxItem item in ScanSubfoldersDepthComboBox.Items)
            {
                if (int.TryParse(item.Tag?.ToString(), out var depth) && depth == _settings.ScanSubfoldersDepth)
                {
                    ScanSubfoldersDepthComboBox.SelectedItem = item;
                    break;
                }
            }

            LocalSendPathTextBox.Text = _settings.LocalSendPath;

            foreach (ComboBoxItem item in LanguageComboBox.Items)
            {
                if (item.Tag is AppLanguage lang && lang == _settings.Language)
                {
                    LanguageComboBox.SelectedItem = item;
                    break;
                }
            }
        }

        private void MangaKeyboardScrollStepSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (MangaKeyboardScrollStepTextBox == null)
            {
                return;
            }

            MangaKeyboardScrollStepTextBox.Text = ((int)e.NewValue).ToString();
        }

        private void MangaKeyboardScrollStepTextBox_LostKeyboardFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
        {
            ApplyMangaKeyboardScrollStepInput();
        }

        private void MangaKeyboardScrollStepTextBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Enter)
            {
                return;
            }

            ApplyMangaKeyboardScrollStepInput();
            e.Handled = true;
        }

        private void ApplyMangaKeyboardScrollStepInput()
        {
            if (MangaKeyboardScrollStepSlider == null || MangaKeyboardScrollStepTextBox == null)
            {
                return;
            }

            var currentValue = MangaKeyboardScrollStepSlider.Value;
            if (!double.TryParse(MangaKeyboardScrollStepTextBox.Text?.Trim(), out var input))
            {
                MangaKeyboardScrollStepTextBox.Text = ((int)currentValue).ToString();
                return;
            }

            var clamped = Math.Clamp(input, MangaKeyboardScrollStepSlider.Minimum, MangaKeyboardScrollStepSlider.Maximum);
            MangaKeyboardScrollStepSlider.Value = clamped;
            MangaKeyboardScrollStepTextBox.Text = ((int)clamped).ToString();
        }

        private void MangaAutoScrollSpeedSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (MangaAutoScrollSpeedTextBox == null)
            {
                return;
            }

            MangaAutoScrollSpeedTextBox.Text = ((int)e.NewValue).ToString();
        }

        private void MangaAutoScrollSpeedTextBox_LostKeyboardFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
        {
            ApplyMangaAutoScrollSpeedInput();
        }

        private void MangaAutoScrollSpeedTextBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Enter)
            {
                return;
            }

            ApplyMangaAutoScrollSpeedInput();
            e.Handled = true;
        }

        private void ApplyMangaAutoScrollSpeedInput()
        {
            if (MangaAutoScrollSpeedSlider == null || MangaAutoScrollSpeedTextBox == null)
            {
                return;
            }

            var currentValue = MangaAutoScrollSpeedSlider.Value;
            if (!double.TryParse(MangaAutoScrollSpeedTextBox.Text?.Trim(), out var input))
            {
                MangaAutoScrollSpeedTextBox.Text = ((int)currentValue).ToString();
                return;
            }

            var clamped = Math.Clamp(input, MangaAutoScrollSpeedSlider.Minimum, MangaAutoScrollSpeedSlider.Maximum);
            MangaAutoScrollSpeedSlider.Value = clamped;
            MangaAutoScrollSpeedTextBox.Text = ((int)clamped).ToString();
        }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {

            if (ViewModeComboBox.SelectedItem is ComboBoxItem viewItem && viewItem.Tag is ViewMode mode)
            {
                _settings.DefaultViewMode = mode;
            }
            if (ThemeComboBox.SelectedItem is ComboBoxItem themeItem && themeItem.Tag is AppTheme theme)
            {
                _settings.Theme = theme;
                ThemeManager.Apply(_settings.Theme);
            }

            if (ScrollWheelComboBox.SelectedItem is ComboBoxItem swItem && swItem.Tag is ScrollWheelBehavior behavior)
            {
                _settings.ScrollWheelBehavior = behavior;
            }

            _settings.SmoothScrollEnabled = SmoothScrollCheckBox.IsChecked == true;
            _settings.SmoothScrollDurationMs = (int)SmoothScrollSpeedSlider.Value;
            if (SmoothScrollModeComboBox.SelectedItem is ComboBoxItem smoothItem && smoothItem.Tag is SmoothScrollMode smoothScrollMode)
            {
                _settings.SmoothScrollMode = smoothScrollMode;
            }

            if (WaterfallLayoutComboBox.SelectedItem is ComboBoxItem waterfallItem && waterfallItem.Tag is WaterfallLayoutMode waterfallLayout)
            {
                _settings.WaterfallLayout = waterfallLayout;
            }

            _settings.WaterfallItemSize = WaterfallItemSizeSlider.Value;
            _settings.WaterfallShowFileName = WaterfallShowFileNameCheckBox.IsChecked == true;

            SaveSharpenSettings();

            if (MapProviderComboBox.SelectedItem is ComboBoxItem mapItem && mapItem.Tag is MapProvider provider)
            {
                _settings.MapProvider = provider;
            }

            if (SingleBarLayoutComboBox.SelectedItem is ComboBoxItem singleLayoutItem &&
                singleLayoutItem.Tag is SingleDoubleBarLayout singleLayout)
            {
                _settings.SingleModeBarLayout = singleLayout;
            }

            if (DoubleBarLayoutComboBox.SelectedItem is ComboBoxItem doubleLayoutItem &&
                doubleLayoutItem.Tag is SingleDoubleBarLayout doubleLayout)
            {
                _settings.DoublePageBarLayout = doubleLayout;
            }

            _settings.SlideshowInterval = (int)IntervalSlider.Value;
            _settings.SlideshowShuffle = ShuffleSlideshowCheckBox.IsChecked ?? false;

            _settings.PreloadCount = (int)PreloadSlider.Value;
            _settings.ThumbnailSize = (int)ThumbnailSlider.Value;
            _settings.MangaGap = MangaGapSlider.Value;
            _settings.MangaPageWidthPercent = (int)MangaPageWidthSlider.Value;
            _settings.MangaKeyboardScrollStep = Math.Clamp(
                MangaKeyboardScrollStepSlider.Value,
                MangaKeyboardScrollStepSlider.Minimum,
                MangaKeyboardScrollStepSlider.Maximum);
            _settings.MangaAutoScrollSpeed = Math.Clamp(
                MangaAutoScrollSpeedSlider.Value,
                MangaAutoScrollSpeedSlider.Minimum,
                MangaAutoScrollSpeedSlider.Maximum);
            _settings.MangaDecodeWidth = (int)MangaDecodeSlider.Value;

            if (ArchiveStrategyComboBox.SelectedItem is ComboBoxItem archiveItem && archiveItem.Tag is ArchiveLoadStrategy strategy)
            {
                _settings.ArchiveLoadStrategy = strategy;
            }

            _settings.FiltersEnabled = EnableFiltersCheckBox.IsChecked ?? false;
            _settings.SizeFilterEnabled = SizeFilterCheckBox.IsChecked ?? false;
            _settings.MinWidth = ParseNonNegativeInt(MinWidthTextBox.Text);
            _settings.MinHeight = ParseNonNegativeInt(MinHeightTextBox.Text);
            _settings.MaxWidth = ParseNonNegativeInt(MaxWidthTextBox.Text);
            _settings.MaxHeight = ParseNonNegativeInt(MaxHeightTextBox.Text);
            _settings.FileSizeFilterEnabled = FileSizeFilterCheckBox.IsChecked ?? false;
            _settings.MinFileSizeKB = ParseNonNegativeInt(MinFileSizeTextBox.Text);
            _settings.MaxFileSizeMB = ParseNonNegativeInt(MaxFileSizeTextBox.Text);

            _settings.RememberWindowPosition = RememberPositionCheckBox.IsChecked ?? true;
            _settings.RememberReadingPosition = RememberReadingCheckBox.IsChecked ?? true;
            _settings.FreezeDuringResize = FreezeDuringResizeCheckBox.IsChecked ?? true;
            _settings.ShowStatusBar = ShowStatusBarCheckBox.IsChecked ?? true;

            _settings.ScanSubfoldersEnabled = ScanSubfoldersCheckBox.IsChecked ?? false;
            if (ScanSubfoldersDepthComboBox.SelectedItem is ComboBoxItem depthItem &&
                int.TryParse(depthItem.Tag?.ToString(), out var depth))
            {
                _settings.ScanSubfoldersDepth = depth;
            }

            _settings.LocalSendPath = LocalSendPathTextBox.Text ?? string.Empty;
            if (LanguageComboBox.SelectedItem is ComboBoxItem langItem &&
                langItem.Tag is AppLanguage selectedLang)
            {
                var oldLang = _settings.Language;
                _settings.Language = selectedLang;

                if (oldLang != selectedLang)
                {
                    LanguageManager.Instance.SetLanguage(selectedLang);
                }
            }
            _settings.Save();
            DialogResult = true;
            Close();
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);

            _favoritesCts?.Cancel();
            _favoritesCts?.Dispose();
            _updateCts?.Cancel();
            _updateCts?.Dispose();
            _imageService.Dispose();
        }

        private async Task RefreshFavoritesAsync()
        {
            _favoritesCts?.Cancel();
            _favoritesCts?.Dispose();
            _favoritesCts = new CancellationTokenSource();
            var token = _favoritesCts.Token;

            FavoriteImageItems.Clear();
            FavoriteFolderItems.Clear();
            FavoriteFolderImageItems.Clear();

            var imageUnique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var bookmark in _settings.Bookmarks
                         .Where(b => b.Type == BookmarkType.Image)
                         .OrderByDescending(b => b.CreatedAt))
            {
                if (string.IsNullOrWhiteSpace(bookmark.FilePath))
                {
                    continue;
                }

                if (!imageUnique.Add(bookmark.FilePath))
                {
                    continue;
                }

                var pathInfo = ResolveBookmarkPath(bookmark.FilePath);
                FavoriteImageItems.Add(new FavoriteItem(bookmark, pathInfo));
            }

            var folderUnique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var bookmark in _settings.Bookmarks
                         .Where(b => b.Type == BookmarkType.Folder)
                         .OrderByDescending(b => b.CreatedAt))
            {
                if (string.IsNullOrWhiteSpace(bookmark.FilePath))
                {
                    continue;
                }

                if (!folderUnique.Add(bookmark.FilePath))
                {
                    continue;
                }

                FavoriteFolderItems.Add(new FavoriteFolderItem(bookmark.FilePath, bookmark.Name, bookmark.CreatedAt, bookmark.IsExpanded));
            }

            ApplyFavoriteImageSort();
            ApplyFavoriteFolderSort();
            UpdateFavoriteFolderCounts();
            SyncExpandedFavoriteFolderImages();

            if (_selectedFavoriteFolder != null)
            {
                var refreshedFolder = FavoriteFolderItems.FirstOrDefault(folder =>
                    string.Equals(folder.FolderPath, _selectedFavoriteFolder.FolderPath, StringComparison.OrdinalIgnoreCase));

                if (refreshedFolder != null)
                {
                    _selectedFavoriteFolder = refreshedFolder;
                    RefreshFavoriteFolderImages(refreshedFolder);
                }
                else
                {
                    ShowFavoriteFolderList();
                }
            }

            try
            {
                await LoadFavoriteThumbnailsAsync(token);
            }
            catch (OperationCanceledException)
            {
            }
        }

        private async Task LoadFavoriteThumbnailsAsync(CancellationToken token)
        {
            var thumbnailSize = Math.Max(40, _settings.ThumbnailSize);

            foreach (var item in FavoriteImageItems)
            {
                if (token.IsCancellationRequested)
                {
                    break;
                }

                if (!item.Exists || item.Thumbnail != null)
                {
                    continue;
                }

                item.IsLoading = true;
                try
                {
                    var imageInfo = ImageInfo.FromFile(item.FilePath);
                    item.Thumbnail = await _imageService.LoadThumbnailAsync(imageInfo, thumbnailSize, token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    item.HasError = true;
                    item.ErrorMessage = ex.Message;
                }
                finally
                {
                    item.IsLoading = false;
                }
            }
        }

        private void OpenFavoriteInExplorer_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: FavoriteItem item } && item.Exists)
            {
                Process.Start("explorer.exe", $"/select,\"{item.FilePath}\"");
            }
        }

        private void RemoveFavorite_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: FavoriteItem item })
            {
                _settings.Bookmarks.RemoveAll(b => b.Type == BookmarkType.Image &&
                                                   string.Equals(b.FilePath, item.BookmarkKey, StringComparison.OrdinalIgnoreCase));
                _settings.Save();
                FavoriteImageItems.Remove(item);
                UpdateFavoriteFolderCounts();
                SyncExpandedFavoriteFolderImages();
                if (_selectedFavoriteFolder != null)
                {
                    RefreshFavoriteFolderImages(_selectedFavoriteFolder);
                }
                NotifyBookmarkStateChanged();
            }
        }

        private void FavoriteFolderSort_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (FavoriteFolderSortComboBox.SelectedItem is ComboBoxItem item &&
                item.Tag is string tag)
            {
                _favoriteFolderSort = tag == "Name" ? FavoriteSortOption.NameAsc : FavoriteSortOption.AddedAtDesc;
                ApplyFavoriteFolderSort();
            }
        }

        private async void AddFavoriteFolder_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = LanguageManager.GetString("Dialog_SelectFavoriteFolder"),
                ShowNewFolderButton = false
            };

            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                if (TryAddFavoriteFolder(dialog.SelectedPath))
                {
                    await RefreshFavoritesAsync();
                    NotifyBookmarkStateChanged();
                }
            }
        }

        private async void AddCurrentFolder_Click(object sender, RoutedEventArgs e)
        {
            if (Owner is not MainWindow mainWindow)
            {
                MessageBox.Show(
            LanguageManager.GetString("Error_CannotGetMainWindow"),
            LanguageManager.GetString("Msg_Hint"),
            MessageBoxButton.OK,
            MessageBoxImage.Information);
                return;
            }

            if (mainWindow.DataContext is not MainViewModel viewModel)
            {
                MessageBox.Show(
           LanguageManager.GetString("Error_CannotGetMainWindowData"),
           LanguageManager.GetString("Msg_Hint"),
           MessageBoxButton.OK,
           MessageBoxImage.Information); 
                return;
            }

            var folderPath = viewModel.CurrentFolderPath ?? string.Empty;
            if (string.IsNullOrWhiteSpace(folderPath) ||
                (!Directory.Exists(folderPath) && !File.Exists(folderPath)))
            {
                MessageBox.Show(
           LanguageManager.GetString("Error_NoCurrentPathToFavorite"),
           LanguageManager.GetString("Msg_Hint"),
           MessageBoxButton.OK,
           MessageBoxImage.Information);
                return;
            }

            if (TryAddFavoriteFolder(folderPath))
            {
                await RefreshFavoritesAsync();
                NotifyBookmarkStateChanged();
            }
        }

        private void OpenFavoriteFolder_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: FavoriteFolderItem folder })
            {
                ShowFavoriteFolderImages(folder);
            }
        }

        private void ToggleFavoriteFolderExpanded_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: FavoriteFolderItem folder })
            {
                folder.IsExpanded = !folder.IsExpanded;

                var bookmark = _settings.Bookmarks.FirstOrDefault(b => b.Type == BookmarkType.Folder &&
                                                                       string.Equals(b.FilePath, folder.FolderPath, StringComparison.OrdinalIgnoreCase));
                if (bookmark != null)
                {
                    bookmark.IsExpanded = folder.IsExpanded;
                    _settings.Save();
                }

                PopulateFavoriteFolderImages(folder);
            }
        }

        private async void OpenFavoriteFolderInViewer_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: FavoriteFolderItem folder } && folder.Exists)
            {
                if (Owner is not MainWindow mainWindow)
                {
                    MessageBox.Show(
                 LanguageManager.GetString("Error_CannotGetMainWindow"),
                 LanguageManager.GetString("Msg_Hint"),
                 MessageBoxButton.OK,
                 MessageBoxImage.Information);
                    return;
                }

                if (mainWindow.DataContext is not MainViewModel viewModel)
                {
                    MessageBox.Show(
               LanguageManager.GetString("Error_CannotGetMainWindowData"),
               LanguageManager.GetString("Msg_Hint"),
               MessageBoxButton.OK,
               MessageBoxImage.Information);
                    return;
                }

                if (Directory.Exists(folder.FolderPath))
                {
                    await viewModel.LoadFolder(folder.FolderPath);
                }
                else if (File.Exists(folder.FolderPath))
                {
                    await viewModel.LoadImageFromPath(folder.FolderPath);
                }
            }
        }

        private void OpenFavoriteFolderInExplorer_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: FavoriteFolderItem folder } && folder.Exists)
            {
                if (Directory.Exists(folder.FolderPath))
                {
                    Process.Start("explorer.exe", $"\"{folder.FolderPath}\"");
                }
                else if (File.Exists(folder.FolderPath))
                {
                    Process.Start("explorer.exe", $"/select,\"{folder.FolderPath}\"");
                }
            }
        }

        private void BackToFavoriteFolders_Click(object sender, RoutedEventArgs e)
        {
            ShowFavoriteFolderList();
        }

        private async void RemoveFavoriteFolder_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: FavoriteFolderItem folder })
            {
                RemoveFavoriteImagesUnderFolders(new[] { folder.FolderPath });
                _settings.Bookmarks.RemoveAll(b => b.Type == BookmarkType.Folder &&
                                                   string.Equals(b.FilePath, folder.FolderPath, StringComparison.OrdinalIgnoreCase));
                _settings.Save();
                await RefreshFavoritesAsync();
                NotifyBookmarkStateChanged();
            }
        }

        private async void RemoveSelectedFavoriteFolders_Click(object sender, RoutedEventArgs e)
        {
            var selected = FavoriteFolderItems.Where(item => item.IsSelected).ToList();
            if (selected.Count == 0)
            {
                return;
            }

            var selectedPaths = selected.Select(item => item.FolderPath).ToList();
            RemoveFavoriteImagesUnderFolders(selectedPaths);

            foreach (var item in selected)
            {
                _settings.Bookmarks.RemoveAll(b => b.Type == BookmarkType.Folder &&
                                                   string.Equals(b.FilePath, item.FolderPath, StringComparison.OrdinalIgnoreCase));
            }

            _settings.Save();
            await RefreshFavoritesAsync();
            NotifyBookmarkStateChanged();
        }

        private async void ClearFavoriteFolders_Click(object sender, RoutedEventArgs e)
        {
            if (FavoriteFolderItems.Count == 0)
            {
                return;
            }

            var result = MessageBox.Show(
            LanguageManager.GetString("Msg_ConfirmClearFolders"),
            LanguageManager.GetString("Msg_Confirm"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
            if (result != MessageBoxResult.Yes)
            {
                return;
            }

            var folderPaths = _settings.Bookmarks
                .Where(b => b.Type == BookmarkType.Folder && !string.IsNullOrWhiteSpace(b.FilePath))
                .Select(b => b.FilePath)
                .ToList();
            RemoveFavoriteImagesUnderFolders(folderPaths);

            _settings.Bookmarks.RemoveAll(b => b.Type == BookmarkType.Folder);
            _settings.Save();
            await RefreshFavoritesAsync();
            NotifyBookmarkStateChanged();
        }

        private void RemoveFavoriteImagesUnderFolders(IEnumerable<string> folderPaths)
        {
            if (folderPaths == null)
            {
                return;
            }

            var normalizedFolders = new List<string>();
            foreach (var folderPath in folderPaths)
            {
                if (string.IsNullOrWhiteSpace(folderPath))
                {
                    continue;
                }

                try
                {
                    normalizedFolders.Add(Path.GetFullPath(folderPath));
                }
                catch
                {
                }
            }

            if (normalizedFolders.Count == 0)
            {
                return;
            }

            _settings.Bookmarks.RemoveAll(b => b.Type == BookmarkType.Image &&
                                               !string.IsNullOrWhiteSpace(b.FilePath) &&
                                               IsImageBookmarkUnderFolders(b.FilePath, normalizedFolders));
        }

        private static bool IsImageBookmarkUnderFolders(string bookmarkKey, List<string> folderPaths)
        {
            var pathInfo = ResolveBookmarkPath(bookmarkKey);
            if (string.IsNullOrWhiteSpace(pathInfo.FilePath))
            {
                return false;
            }

            foreach (var folderPath in folderPaths)
            {
                if (IsPathUnderFolder(pathInfo.FilePath, folderPath))
                {
                    return true;
                }
            }

            return false;
        }

        private void NotifyBookmarkStateChanged()
        {
            if (Owner is MainWindow mainWindow && mainWindow.DataContext is MainViewModel viewModel)
            {
                viewModel.RefreshBookmarkStates();
            }
        }

        private async void OpenFavoriteInViewer_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: FavoriteItem item })
            {
                return;
            }

            if (!item.Exists || string.IsNullOrWhiteSpace(item.FilePath))
            {
                MessageBox.Show(
            LanguageManager.GetString("Error_FileNotExistOrCannotOpen"),
            LanguageManager.GetString("Msg_Hint"),
            MessageBoxButton.OK,
            MessageBoxImage.Information); 
                return;
            }

            if (Owner is not MainWindow mainWindow)
            {
                MessageBox.Show(
            LanguageManager.GetString("Error_CannotGetMainWindow"),
            LanguageManager.GetString("Msg_Hint"),
            MessageBoxButton.OK,
            MessageBoxImage.Information); 
                return;
            }

            if (mainWindow.DataContext is not MainViewModel viewModel)
            {
                MessageBox.Show(
            LanguageManager.GetString("Error_CannotGetMainWindowData"),
            LanguageManager.GetString("Msg_Hint"),
            MessageBoxButton.OK,
            MessageBoxImage.Information);
                return;
            }

            if (item.SourceKind == BookmarkSourceKind.PdfPage)
            {
                await viewModel.LoadPdf(item.FilePath);
                if (item.PageIndex >= 0 && viewModel.Images.Count > 0)
                {
                    viewModel.CurrentIndex = Math.Min(item.PageIndex, viewModel.Images.Count - 1);
                }
                return;
            }

            if (item.SourceKind == BookmarkSourceKind.ZipEntry && !string.IsNullOrWhiteSpace(item.ArchiveEntryPath))
            {
                await viewModel.LoadArchive(item.FilePath);
                var targetIndex = viewModel.Images
                    .Select((image, index) => new { image, index })
                    .FirstOrDefault(pair => pair.image.SourceKind == ImageSourceKind.ZipEntry &&
                                            string.Equals(pair.image.ArchiveEntryPath, item.ArchiveEntryPath, StringComparison.OrdinalIgnoreCase))
                    ?.index ?? -1;

                if (targetIndex >= 0)
                {
                    viewModel.CurrentIndex = targetIndex;
                }
                return;
            }

            await viewModel.LoadImageFromPath(item.FilePath);
        }

        private static void RebuildCollection<T>(ObservableCollection<T> target, IEnumerable<T> items)
        {
            target.Clear();
            foreach (var item in items)
            {
                target.Add(item);
            }
        }

        private void ApplyFavoriteImageSort()
        {
            var sorted = _favoriteImageSort switch
            {
                FavoriteSortOption.NameAsc => FavoriteImageItems
                    .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList(),
                _ => FavoriteImageItems
                    .OrderByDescending(item => item.CreatedAt)
                    .ToList()
            };

            RebuildCollection(FavoriteImageItems, sorted);
            SyncExpandedFavoriteFolderImages();
        }

        private void ApplyFavoriteFolderSort()
        {
            var sorted = _favoriteFolderSort switch
            {
                FavoriteSortOption.NameAsc => FavoriteFolderItems
                    .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList(),
                _ => FavoriteFolderItems
                    .OrderByDescending(item => item.CreatedAt)
                    .ToList()
            };

            RebuildCollection(FavoriteFolderItems, sorted);
        }

        private void SyncExpandedFavoriteFolderImages()
        {
            foreach (var folder in FavoriteFolderItems)
            {
                PopulateFavoriteFolderImages(folder);
            }
        }

        private void PopulateFavoriteFolderImages(FavoriteFolderItem folder)
        {
            if (!folder.IsExpanded)
            {
                folder.Images.Clear();
                return;
            }

            var filtered = FavoriteImageItems.Where(item => IsImageUnderFolder(item, folder.FolderPath));
            IEnumerable<FavoriteItem> sorted = _favoriteImageSort switch
            {
                FavoriteSortOption.NameAsc => filtered.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase),
                _ => filtered.OrderByDescending(item => item.CreatedAt)
            };

            RebuildCollection(folder.Images, sorted);
        }

        private void UpdateFavoriteFolderCounts()
        {
            foreach (var folder in FavoriteFolderItems)
            {
                var images = FavoriteImageItems.Where(item => IsImageUnderFolder(item, folder.FolderPath)).ToList();
                folder.FavoriteImageCount = images.Count;

                var covers = images.Where(item => item.Exists).OrderByDescending(item => item.CreatedAt).Take(3).ToList();
                folder.Cover1 = covers.ElementAtOrDefault(0);
                folder.Cover2 = covers.ElementAtOrDefault(1);
                folder.Cover3 = covers.ElementAtOrDefault(2);
            }
        }

        private void RefreshFavoriteFolderImages(FavoriteFolderItem folder)
        {
            var filtered = FavoriteImageItems.Where(item => IsImageUnderFolder(item, folder.FolderPath));
            IEnumerable<FavoriteItem> sorted = _favoriteImageSort switch
            {
                FavoriteSortOption.NameAsc => filtered.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase),
                _ => filtered.OrderByDescending(item => item.CreatedAt)
            };

            RebuildCollection(FavoriteFolderImageItems, sorted);

            if (FavoriteFolderImagesTitle != null)
            {
                FavoriteFolderImagesTitle.Text = folder.Name;
            }
        }

        private void ShowFavoriteFoldersTab()
        {
            if (FavoriteFoldersPanel == null)
            {
                return;
            }

            FavoriteFoldersPanel.Visibility = Visibility.Visible;
            ShowFavoriteFolderList();
        }

        private void ShowFavoriteFolderList()
        {
            if (FavoriteFoldersListPanel == null || FavoriteFolderImagesPanel == null)
            {
                return;
            }

            FavoriteFoldersListPanel.Visibility = Visibility.Visible;
            FavoriteFolderImagesPanel.Visibility = Visibility.Collapsed;
            FavoriteFolderImageItems.Clear();
            _selectedFavoriteFolder = null;

            if (FavoriteFolderImagesTitle != null)
            {
                FavoriteFolderImagesTitle.Text = LanguageManager.GetString("Favorites_FoldersTitle");
            }
        }

        private void ShowFavoriteFolderImages(FavoriteFolderItem folder)
        {
            if (FavoriteFoldersListPanel == null || FavoriteFolderImagesPanel == null)
            {
                return;
            }

            _selectedFavoriteFolder = folder;
            FavoriteFoldersListPanel.Visibility = Visibility.Collapsed;
            FavoriteFolderImagesPanel.Visibility = Visibility.Visible;
            RefreshFavoriteFolderImages(folder);
        }

        private bool TryAddFavoriteFolder(string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath) ||
                (!Directory.Exists(folderPath) && !File.Exists(folderPath)))
            {
                MessageBox.Show(
                    LanguageManager.GetString("Error_PathNotExist"),
                    LanguageManager.GetString("Msg_Hint"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return false;
            }

            var normalized = Path.GetFullPath(folderPath);
            if (_settings.Bookmarks.Any(b => b.Type == BookmarkType.Folder &&
                                             string.Equals(b.FilePath, normalized, StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show(
                    LanguageManager.GetString("Error_FolderAlreadyInFavorites"),
                    LanguageManager.GetString("Msg_Hint"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return false;
            }

            var displayName = Path.GetFileName(normalized);
            if (string.IsNullOrWhiteSpace(displayName))
            {
                displayName = normalized;
            }

            _settings.Bookmarks.Add(new Bookmark
            {
                FilePath = normalized,
                Name = displayName,
                Type = BookmarkType.Folder,
                SortKey = displayName,
                CreatedAt = DateTime.Now,
                IsExpanded = true
            });

            _settings.Save();
            return true;
        }
        private static bool IsImageUnderFolder(FavoriteItem item, string folderPath)
        {
            return IsPathUnderFolder(item.FilePath, folderPath);
        }

        private static bool IsPathUnderFolder(string itemPath, string folderPath)
        {
            if (string.IsNullOrWhiteSpace(itemPath) || string.IsNullOrWhiteSpace(folderPath))
            {
                return false;
            }

            try
            {
                var itemFullPath = Path.GetFullPath(itemPath);
                var folderFullPath = Path.GetFullPath(folderPath);
                if (string.Equals(itemFullPath, folderFullPath, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (!folderFullPath.EndsWith(Path.DirectorySeparatorChar))
                {
                    folderFullPath += Path.DirectorySeparatorChar;
                }

                return itemFullPath.StartsWith(folderFullPath, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static BookmarkPathInfo ResolveBookmarkPath(string bookmarkKey)
        {
            if (bookmarkKey.StartsWith("pdf:", StringComparison.OrdinalIgnoreCase))
            {
                var payload = bookmarkKey.Substring(4);
                var separatorIndex = payload.IndexOf("|page=", StringComparison.OrdinalIgnoreCase);
                var pdfPath = separatorIndex >= 0 ? payload.Substring(0, separatorIndex) : payload;
                return new BookmarkPathInfo(pdfPath, BookmarkSourceKind.PdfPage, null);
            }

            if (bookmarkKey.StartsWith("zip:", StringComparison.OrdinalIgnoreCase))
            {
                var payload = bookmarkKey.Substring(4);
                var separatorIndex = payload.IndexOf('|');
                if (separatorIndex >= 0)
                {
                    var archivePath = payload.Substring(0, separatorIndex);
                    var entryPath = payload.Substring(separatorIndex + 1);
                    return new BookmarkPathInfo(archivePath, BookmarkSourceKind.ZipEntry, entryPath);
                }

                return new BookmarkPathInfo(payload, BookmarkSourceKind.ZipEntry, null);
            }

            return new BookmarkPathInfo(bookmarkKey, BookmarkSourceKind.File, null);
        }

        private void BrowseLocalSendButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Filter = LanguageManager.GetString("Filter_LocalSendExecutable"),
                Title = LanguageManager.GetString("Dialog_SelectLocalSendExecutable")
            };

            if (dialog.ShowDialog() == true)
            {
                LocalSendPathTextBox.Text = dialog.FileName;
            }
        }

        private static int ParseNonNegativeInt(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return 0;
            }

            if (int.TryParse(text.Trim(), out var value))
            {
                return Math.Max(0, value);
            }

            return 0;
        }

        private void OpenWebsite_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(WebsiteUrl))
                {
                    string url = WebsiteUrl;
                    if (!url.StartsWith("http://") && !url.StartsWith("https://"))
                    {
                        url = "https://" + url;
                    }

                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = url,
                        UseShellExecute = true
                    });
                }
                else
                {
                    System.Windows.MessageBox.Show(
                        LanguageManager.GetString("Error_WebsiteUrlNotSet"),
                        LanguageManager.GetString("Msg_Hint"),
                        System.Windows.MessageBoxButton.OK,
                        System.Windows.MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show(
                    string.Format(LanguageManager.GetString("Error_OpenWebsiteFailed"), ex.Message),
                    LanguageManager.GetString("Msg_Hint"),
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Error);
            }
        }

        private async void CheckForUpdatesButton_Click(object sender, RoutedEventArgs e)
        {
            if (CheckForUpdatesButton == null)
            {
                return;
            }

            _updateCts?.Cancel();
            _updateCts?.Dispose();
            _updateCts = new CancellationTokenSource();
            var token = _updateCts.Token;

            CheckForUpdatesButton.IsEnabled = false;
            CheckForUpdatesButton.SetResourceReference(ContentControl.ContentProperty, "Button_CheckingForUpdates");
            UpdateStatusText.SetResourceReference(TextBlock.TextProperty, "Settings_CheckingForUpdates");
            UpdateResultCard.Visibility = Visibility.Collapsed;

            try
            {
                var latestUpdate = await _updateService.GetLatestReleaseAsync(token);
                if (latestUpdate == null)
                {
                    UpdateStatusText.SetResourceReference(TextBlock.TextProperty, "Settings_UpdateUnavailable");
                    return;
                }

                _latestUpdate = latestUpdate;
                var currentVersion = UpdateService.GetCurrentVersion();
                if (!UpdateService.IsNewer(latestUpdate, currentVersion))
                {
                    UpdateStatusText.SetResourceReference(TextBlock.TextProperty, "Settings_AlreadyUpToDate");
                    return;
                }

                UpdateStatusText.SetResourceReference(TextBlock.TextProperty, "Settings_UpdateAvailable");
                UpdateVersionText.Text = string.Format(
                    LanguageManager.GetString("Settings_NewVersionAvailable"),
                    latestUpdate.Version.ToString(3));
                UpdateNotesText.Text = string.IsNullOrWhiteSpace(latestUpdate.ReleaseNotes)
                    ? LanguageManager.GetString("Settings_NoReleaseNotes")
                    : latestUpdate.ReleaseNotes.Trim();
                DownloadX64Button.Visibility = latestUpdate.X64Asset == null
                    ? Visibility.Collapsed
                    : Visibility.Visible;
                DownloadX86Button.Visibility = latestUpdate.X86Asset == null
                    ? Visibility.Collapsed
                    : Visibility.Visible;
                UpdateResultCard.Visibility = Visibility.Visible;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                UpdateStatusText.SetResourceReference(TextBlock.TextProperty, "Settings_UpdateUnavailable");
            }
            catch
            {
                UpdateStatusText.SetResourceReference(TextBlock.TextProperty, "Settings_UpdateFailed");
            }
            finally
            {
                CheckForUpdatesButton.IsEnabled = true;
                CheckForUpdatesButton.SetResourceReference(ContentControl.ContentProperty, "Button_CheckForUpdates");
            }
        }

        private void DownloadX64Button_Click(object sender, RoutedEventArgs e)
        {
            OpenUpdateUrl(_latestUpdate?.X64Asset?.DownloadUrl);
        }

        private void DownloadX86Button_Click(object sender, RoutedEventArgs e)
        {
            OpenUpdateUrl(_latestUpdate?.X86Asset?.DownloadUrl);
        }

        private void OpenReleaseButton_Click(object sender, RoutedEventArgs e)
        {
            OpenUpdateUrl(_latestUpdate?.ReleaseUrl);
        }

        private void OpenUpdateUrl(Uri? uri)
        {
            if (uri == null || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = uri.AbsoluteUri,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    string.Format(LanguageManager.GetString("Error_OpenWebsiteFailed"), ex.Message),
                    LanguageManager.GetString("Msg_Hint"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void InitializeAssociationOptions()
        {
            AssociationOptions.Clear();
            AssociationNormalOptions.Clear();
            AssociationRawOptions.Clear();
            foreach (var ext in ImageService.SupportedExtensions)
            {
                var option = new AssociationOption(ext, true);
                AssociationOptions.Add(option);
                if (IsRawExtension(ext))
                {
                    AssociationRawOptions.Add(option);
                }
                else
                {
                    AssociationNormalOptions.Add(option);
                }
            }
        }

        private static bool IsRawExtension(string extension)
        {
            if (string.IsNullOrWhiteSpace(extension))
            {
                return false;
            }

            var normalized = extension.StartsWith(".")
                ? extension
                : $".{extension}";

            return RawExtensionSet.Contains(normalized);
        }

        private void SelectAllAssociations_Click(object sender, RoutedEventArgs e)
        {
            foreach (var opt in AssociationOptions)
            {
                opt.IsSelected = true;
            }
        }

        private void ClearAllAssociations_Click(object sender, RoutedEventArgs e)
        {
            foreach (var opt in AssociationOptions)
            {
                opt.IsSelected = false;
            }
        }

        private void ApplyAssociationsButton_Click(object sender, RoutedEventArgs e)
        {
            var selected = AssociationOptions.Where(o => o.IsSelected).Select(o => o.Extension).ToList();
            if (selected.Count == 0)
            {
                MessageBox.Show(
           LanguageManager.GetString("Msg_SelectFormat"),
           LanguageManager.GetString("Msg_Hint"),
           MessageBoxButton.OK,
           MessageBoxImage.Information);
                return;
            }

            var result = TryRegisterAsDefaultViewer(selected);
            if (result.success)
            {
                var formats = string.Join("/", selected.Select(e2 => e2.TrimStart('.').ToUpperInvariant()));
                var msg = LanguageManager.GetString("Msg_AssociationSuccess", formats);
                MessageBox.Show(
                    msg,
                    LanguageManager.GetString("Msg_Complete"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            else
            {
                var msg = LanguageManager.GetString("Msg_AssociationFailed", result.errorMessage ?? "");
                MessageBox.Show(
                    msg,
                    LanguageManager.GetString("Msg_Hint"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private (bool success, string? errorMessage) TryRegisterAsDefaultViewer(IReadOnlyList<string> extensions)
        {
            try
            {
                var exePath = Process.GetCurrentProcess().MainModule?.FileName;
                if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                {
                    return (false, LanguageManager.GetString("Error_CannotDeterminePath"));
                }

                const string progId = "ImageViewer.image";
                const string description = "ImageViewer Image";

                using (var progIdKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{progId}"))
                {
                    progIdKey?.SetValue(string.Empty, description);
                    progIdKey?.CreateSubKey("DefaultIcon")?.SetValue(string.Empty, $"\"{exePath}\",0");
                    progIdKey?.CreateSubKey(@"shell\open\command")?.SetValue(string.Empty, $"\"{exePath}\" \"%1\"");
                }

                foreach (var ext in extensions)
                {
                    using (var extKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ext}"))
                    {
                        extKey?.SetValue(string.Empty, progId, RegistryValueKind.String);
                    }

                    using (var openWith = Registry.CurrentUser.CreateSubKey($@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\{ext}\OpenWithProgids"))
                    {
                        openWith?.SetValue(progId, string.Empty, RegistryValueKind.String);
                    }

                    Registry.CurrentUser.DeleteSubKeyTree($@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\{ext}\UserChoice", false);
                }

                return (true, null);
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }

        private enum FavoriteSortOption
        {
            AddedAtDesc,
            NameAsc
        }

        public enum BookmarkSourceKind
        {
            File,
            PdfPage,
            ZipEntry
        }

        public sealed class BookmarkPathInfo
        {
            public BookmarkPathInfo(string filePath, BookmarkSourceKind sourceKind, string? archiveEntryPath)
            {
                FilePath = filePath;
                SourceKind = sourceKind;
                ArchiveEntryPath = archiveEntryPath;
            }

            public string FilePath { get; }
            public BookmarkSourceKind SourceKind { get; }
            public string? ArchiveEntryPath { get; }
        }

        public sealed partial class AssociationOption : ObservableObject
        {
            public string Extension { get; }
            public string DisplayName { get; }

            [ObservableProperty]
            private bool _isSelected;

            public AssociationOption(string extension, bool isSelected)
            {
                Extension = extension;
                DisplayName = extension.TrimStart('.').ToUpperInvariant();
                _isSelected = isSelected;
            }
        }

        public sealed partial class FavoriteItem : ObservableObject
        {
            public string BookmarkKey { get; }
            public string FilePath { get; }
            public string DisplayPath { get; }
            public string Name { get; }
            public DateTime CreatedAt { get; }
            public int PageIndex { get; }
            public BookmarkSourceKind SourceKind { get; }
            public string? ArchiveEntryPath { get; }
            public bool Exists { get; }

            [ObservableProperty]
            private BitmapSource? _thumbnail;

            [ObservableProperty]
            private bool _isLoading;

            [ObservableProperty]
            private bool _isSelected;

            [ObservableProperty]
            private bool _hasError;

            [ObservableProperty]
            private string _errorMessage = string.Empty;

            public FavoriteItem(Bookmark bookmark, BookmarkPathInfo pathInfo)
            {
                BookmarkKey = bookmark.FilePath;
                FilePath = pathInfo.FilePath;
                DisplayPath = bookmark.FilePath;
                var displayName = string.IsNullOrWhiteSpace(bookmark.Name)
                    ? System.IO.Path.GetFileName(pathInfo.FilePath)
                    : bookmark.Name;
                if (string.IsNullOrWhiteSpace(displayName))
                {
                    displayName = pathInfo.FilePath;
                }
                Name = displayName;
                CreatedAt = bookmark.CreatedAt;
                PageIndex = bookmark.PageIndex;
                SourceKind = pathInfo.SourceKind;
                ArchiveEntryPath = pathInfo.ArchiveEntryPath;
                Exists = !string.IsNullOrWhiteSpace(pathInfo.FilePath) && File.Exists(pathInfo.FilePath);
            }
        }

        public sealed partial class FavoriteFolderItem : ObservableObject
        {
            public string FolderPath { get; }
            public string Name { get; }
            public DateTime CreatedAt { get; }
            public bool Exists { get; }
            public ObservableCollection<FavoriteItem> Images { get; } = new();

            [ObservableProperty]
            private int _favoriteImageCount;

            [ObservableProperty]
            private bool _isExpanded;

            [ObservableProperty]
            private bool _isSelected;

            [ObservableProperty]
            private FavoriteItem? _cover1;

            [ObservableProperty]
            private FavoriteItem? _cover2;

            [ObservableProperty]
            private FavoriteItem? _cover3;

            public FavoriteFolderItem(string folderPath, string name, DateTime createdAt, bool isExpanded)
            {
                FolderPath = folderPath;
                var displayName = string.IsNullOrWhiteSpace(name) ? System.IO.Path.GetFileName(folderPath) : name;
                if (string.IsNullOrWhiteSpace(displayName))
                {
                    displayName = folderPath;
                }
                Name = displayName;
                CreatedAt = createdAt;
                Exists = Directory.Exists(folderPath) || File.Exists(folderPath);
                _isExpanded = isExpanded;
            }
        }
    }
}
