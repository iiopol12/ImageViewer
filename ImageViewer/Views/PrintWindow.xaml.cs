using System;
using System.Drawing.Printing;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ImageViewer.Views
{
    public partial class PrintWindow : Window
    {
        private BitmapSource _imageToPrint;
        private string _imagePath;
        private PrintQueue _selectedPrinter;

        private double _paperWidthMm = 210;
        private double _paperHeightMm = 297;

        private double _marginTop = 10;
        private double _marginBottom = 10;
        private double _marginLeft = 10;
        private double _marginRight = 10;

        private int _copies = 1;

        public PrintWindow(BitmapSource image, string imagePath = null)
        {
            InitializeComponent();

            _imageToPrint = image;
            _imagePath = imagePath;

            InitializePrinters();

            PreviewImage.Source = image;

            UpdateImageInfo();

            UpdatePreview();
        }

        private void InitializePrinters()
        {
            try
            {
                var printServer = new LocalPrintServer();
                var printQueues = printServer.GetPrintQueues();

                foreach (var printer in printQueues)
                {
                    PrinterComboBox.Items.Add(new ComboBoxItem
                    {
                        Content = printer.Name,
                        Tag = printer
                    });
                }

                var defaultPrinter = LocalPrintServer.GetDefaultPrintQueue();
                if (defaultPrinter != null)
                {
                    for (int i = 0; i < PrinterComboBox.Items.Count; i++)
                    {
                        var item = PrinterComboBox.Items[i] as ComboBoxItem;
                        if (item?.Tag is PrintQueue pq && pq.Name == defaultPrinter.Name)
                        {
                            PrinterComboBox.SelectedIndex = i;
                            _selectedPrinter = pq;
                            break;
                        }
                    }
                }

                if (PrinterComboBox.SelectedIndex < 0 && PrinterComboBox.Items.Count > 0)
                {
                    PrinterComboBox.SelectedIndex = 0;
                }
            }
            catch (Exception ex)
            {
                StatusText.Text = $"獲取印表機列表失敗: {ex.Message}";
            }
        }

        private void UpdateImageInfo()
        {
            if (_imageToPrint != null)
            {
                var info = $"尺寸: {_imageToPrint.PixelWidth} × {_imageToPrint.PixelHeight} 畫素\n";
                info += $"DPI: {_imageToPrint.DpiX:F0} × {_imageToPrint.DpiY:F0}";

                if (!string.IsNullOrEmpty(_imagePath))
                {
                    var fileName = System.IO.Path.GetFileName(_imagePath);
                    info = $"檔案: {fileName}\n" + info;
                }

                ImageInfoText.Text = info;
            }
        }

        private void UpdatePreview()
        {
            if (_imageToPrint == null) return;

            bool isLandscape = LandscapeRadio.IsChecked == true;
            double paperWidth = isLandscape ? _paperHeightMm : _paperWidthMm;
            double paperHeight = isLandscape ? _paperWidthMm : _paperHeightMm;

            PaperPreview.Width = paperWidth;
            PaperPreview.Height = paperHeight;

            double printableWidth = paperWidth - _marginLeft - _marginRight;
            double printableHeight = paperHeight - _marginTop - _marginBottom;

            var scaleMode = GetSelectedScaleMode();

            bool centerImage = CenterImageCheckBox.IsChecked == true;

            var imageMargin = new Thickness(_marginLeft, _marginTop, _marginRight, _marginBottom);

            switch (scaleMode)
            {
                case "Fit":
                    PreviewImage.Stretch = Stretch.Uniform;
                    PreviewImage.Margin = imageMargin;
                    PreviewImage.HorizontalAlignment = centerImage ? HorizontalAlignment.Center : HorizontalAlignment.Left;
                    PreviewImage.VerticalAlignment = centerImage ? VerticalAlignment.Center : VerticalAlignment.Top;
                    break;

                case "Fill":
                    PreviewImage.Stretch = Stretch.UniformToFill;
                    PreviewImage.Margin = imageMargin;
                    PreviewImage.HorizontalAlignment = HorizontalAlignment.Center;
                    PreviewImage.VerticalAlignment = VerticalAlignment.Center;
                    PrintPreviewContainer.ClipToBounds = true;
                    break;

                case "Original":
                    PreviewImage.Stretch = Stretch.None;
                    PreviewImage.Margin = imageMargin;
                    PreviewImage.HorizontalAlignment = centerImage ? HorizontalAlignment.Center : HorizontalAlignment.Left;
                    PreviewImage.VerticalAlignment = centerImage ? VerticalAlignment.Center : VerticalAlignment.Top;
                    break;

                case "Stretch":
                    PreviewImage.Stretch = Stretch.Fill;
                    PreviewImage.Margin = imageMargin;
                    PreviewImage.HorizontalAlignment = HorizontalAlignment.Stretch;
                    PreviewImage.VerticalAlignment = VerticalAlignment.Stretch;
                    break;
            }
        }

        private string GetSelectedScaleMode()
        {
            var selectedItem = ScaleModeComboBox.SelectedItem as ComboBoxItem;
            return selectedItem?.Tag?.ToString() ?? "Fit";
        }

        private void UpdatePaperSize()
        {
            var selectedItem = PaperSizeComboBox.SelectedItem as ComboBoxItem;
            var paperTag = selectedItem?.Tag?.ToString() ?? "A4";

            switch (paperTag)
            {
                case "A4":
                    _paperWidthMm = 210;
                    _paperHeightMm = 297;
                    break;
                case "A3":
                    _paperWidthMm = 297;
                    _paperHeightMm = 420;
                    break;
                case "A5":
                    _paperWidthMm = 148;
                    _paperHeightMm = 210;
                    break;
                case "Letter":
                    _paperWidthMm = 216;
                    _paperHeightMm = 279;
                    break;
                case "4x6":
                    _paperWidthMm = 102;
                    _paperHeightMm = 152;
                    break;
                case "5x7":
                    _paperWidthMm = 127;
                    _paperHeightMm = 178;
                    break;
            }
        }

        private void ParseMargins()
        {
            if (double.TryParse(MarginTopTextBox.Text, out double top))
                _marginTop = Math.Max(0, top);
            if (double.TryParse(MarginBottomTextBox.Text, out double bottom))
                _marginBottom = Math.Max(0, bottom);
            if (double.TryParse(MarginLeftTextBox.Text, out double left))
                _marginLeft = Math.Max(0, left);
            if (double.TryParse(MarginRightTextBox.Text, out double right))
                _marginRight = Math.Max(0, right);
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            }
            else
            {
                DragMove();
            }
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void PrinterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var selectedItem = PrinterComboBox.SelectedItem as ComboBoxItem;
            _selectedPrinter = selectedItem?.Tag as PrintQueue;

            if (_selectedPrinter != null)
            {
                StatusText.Text = $"已選擇: {_selectedPrinter.Name}";
            }
        }

        private void PaperSizeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdatePaperSize();
            UpdatePreview();
        }

        private void Orientation_Changed(object sender, RoutedEventArgs e)
        {
            UpdatePreview();
        }

        private void ScaleModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdatePreview();
        }

        private void Margin_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!IsLoaded) return; 
            ParseMargins();
            UpdatePreview();
        }

        private void CenterImage_Changed(object sender, RoutedEventArgs e)
        {
            UpdatePreview();
        }

        private void DecreaseCopies_Click(object sender, RoutedEventArgs e)
        {
            if (_copies > 1)
            {
                _copies--;
                CopiesTextBox.Text = _copies.ToString();
            }
        }

        private void IncreaseCopies_Click(object sender, RoutedEventArgs e)
        {
            if (_copies < 99)
            {
                _copies++;
                CopiesTextBox.Text = _copies.ToString();
            }
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void PrintButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_selectedPrinter == null)
                {
                    MessageBox.Show("請選擇印表機", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                if (int.TryParse(CopiesTextBox.Text, out int copies))
                {
                    _copies = Math.Max(1, Math.Min(99, copies));
                }

                PrintImage();

                DialogResult = true;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"列印失敗: {ex.Message}", "錯誤", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void PrintImage()
        {
            var printDialog = new PrintDialog();

            if (_selectedPrinter != null)
            {
                printDialog.PrintQueue = _selectedPrinter;
            }

            printDialog.PrintTicket.CopyCount = _copies;

            bool isLandscape = LandscapeRadio.IsChecked == true;
            printDialog.PrintTicket.PageOrientation = isLandscape
                ? PageOrientation.Landscape
                : PageOrientation.Portrait;

            var visual = CreatePrintVisual(printDialog);

            string documentName = !string.IsNullOrEmpty(_imagePath)
                ? System.IO.Path.GetFileName(_imagePath)
                : "圖片列印";

            printDialog.PrintVisual(visual, documentName);

            StatusText.Text = "列印任務已傳送";
        }

        private DrawingVisual CreatePrintVisual(PrintDialog printDialog)
        {
            var visual = new DrawingVisual();

            using (var dc = visual.RenderOpen())
            {
                var printableArea = printDialog.PrintableAreaWidth;
                var printableHeight = printDialog.PrintableAreaHeight;

                double mmToPixel = 96.0 / 25.4;
                double marginTop = _marginTop * mmToPixel;
                double marginBottom = _marginBottom * mmToPixel;
                double marginLeft = _marginLeft * mmToPixel;
                double marginRight = _marginRight * mmToPixel;

                double availableWidth = printableArea - marginLeft - marginRight;
                double availableHeight = printableHeight - marginTop - marginBottom;

                double imageWidth = _imageToPrint.PixelWidth;
                double imageHeight = _imageToPrint.PixelHeight;

                var scaleMode = GetSelectedScaleMode();
                double finalWidth, finalHeight, finalX, finalY;

                switch (scaleMode)
                {
                    case "Fit":
                        var fitScale = Math.Min(availableWidth / imageWidth, availableHeight / imageHeight);
                        finalWidth = imageWidth * fitScale;
                        finalHeight = imageHeight * fitScale;
                        break;

                    case "Fill":
                        var fillScale = Math.Max(availableWidth / imageWidth, availableHeight / imageHeight);
                        finalWidth = imageWidth * fillScale;
                        finalHeight = imageHeight * fillScale;
                        break;

                    case "Original":
                        finalWidth = imageWidth;
                        finalHeight = imageHeight;
                        break;

                    case "Stretch":
                        finalWidth = availableWidth;
                        finalHeight = availableHeight;
                        break;

                    default:
                        finalWidth = availableWidth;
                        finalHeight = availableHeight;
                        break;
                }

                bool centerImage = CenterImageCheckBox.IsChecked == true;
                if (centerImage)
                {
                    finalX = marginLeft + (availableWidth - finalWidth) / 2;
                    finalY = marginTop + (availableHeight - finalHeight) / 2;
                }
                else
                {
                    finalX = marginLeft;
                    finalY = marginTop;
                }

                var rect = new Rect(finalX, finalY, finalWidth, finalHeight);
                dc.DrawImage(_imageToPrint, rect);
            }

            return visual;
        }

    }
}
