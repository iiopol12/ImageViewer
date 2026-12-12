using System;
using System.IO;
using System.Linq;
using System.Resources;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ImageViewer.Helpers
{
    internal static class StartupAssets
    {
        private const string TitleIconResourceKey = "assets/appicon-20.png";

        private static readonly string[] WarmFontFamilies =
        {
            "Segoe UI",
            "Segoe MDL2 Assets",
            "Segoe UI Symbol",
            "Segoe UI Emoji"
        };

        private static Task<ImageSource?>? _titleIcon;

        public static Task<ImageSource?> TitleIcon => _titleIcon ??= Task.Run(LoadTitleIcon);

        public static void Start()
        {
            _ = TitleIcon;
            _ = Task.Run(WarmFonts);

            var thread = new System.Threading.Thread(WarmPropertyDescriptors)
            {
                IsBackground = true,
                Name = "StartupDescriptorWarmup"
            };
            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            thread.Start();
        }

        private static void WarmPropertyDescriptors()
        {
            try
            {
                var started = System.Diagnostics.Stopwatch.StartNew();
                var windowType = typeof(ImageViewer.Views.MainWindow);
                _ = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(Window.TemplateProperty, windowType);
                _ = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(FrameworkElement.FlowDirectionProperty, windowType);
                StartupTrace.Log($"背景預備：屬性描述完成（{started.Elapsed.TotalMilliseconds:F0}ms）");
            }
            catch (Exception ex)
            {
                StartupTrace.Log($"背景預備：屬性描述失敗 {ex.GetType().Name}");
            }

            WarmXamlControls();
        }

        private static void WarmXamlControls()
        {
            try
            {
                var started = System.Diagnostics.Stopwatch.StartNew();
                var view = new ImageViewer.Views.StartupWarmupView();
                var created = started.Elapsed.TotalMilliseconds;
                view.Measure(new Size(800, 600));
                view.Arrange(new Rect(0, 0, 800, 600));
                StartupTrace.Log($"背景預備：XAML 元件完成（建立 {created:F0}ms，排版 {started.Elapsed.TotalMilliseconds - created:F0}ms）");
            }
            catch (Exception ex)
            {
                var inner = ex;
                while (inner.InnerException != null)
                {
                    inner = inner.InnerException;
                }

                StartupTrace.Log($"背景預備：XAML 元件失敗 {ex.GetType().Name} {ex.Message} ← {inner.GetType().Name} {inner.Message}");
            }
        }

        private static ImageSource? LoadTitleIcon()
        {
            try
            {
                var assembly = typeof(StartupAssets).Assembly;
                var resourceName = assembly.GetManifestResourceNames()
                    .FirstOrDefault(name => name.EndsWith(".g.resources", StringComparison.OrdinalIgnoreCase));
                if (resourceName == null)
                {
                    return null;
                }

                using var resources = assembly.GetManifestResourceStream(resourceName);
                if (resources == null)
                {
                    return null;
                }

                using var reader = new ResourceReader(resources);
                var enumerator = reader.GetEnumerator();
                while (enumerator.MoveNext())
                {
                    if (!string.Equals(enumerator.Key as string, TitleIconResourceKey, StringComparison.OrdinalIgnoreCase) ||
                        enumerator.Value is not Stream stream)
                    {
                        continue;
                    }

                    using (stream)
                    {
                        var bitmap = new BitmapImage();
                        bitmap.BeginInit();
                        bitmap.CacheOption = BitmapCacheOption.OnLoad;
                        bitmap.StreamSource = stream;
                        bitmap.EndInit();
                        bitmap.Freeze();
                        StartupTrace.Log("背景預備：標題列圖示解碼完成");
                        return bitmap;
                    }
                }
            }
            catch (Exception ex)
            {
                StartupTrace.Log($"背景預備：標題列圖示失敗 {ex.GetType().Name}");
            }

            return null;
        }

        private static void WarmFonts()
        {
            try
            {
                _ = SystemFonts.MessageFontFamily;
                foreach (var name in WarmFontFamilies)
                {
                    var typeface = new Typeface(new FontFamily(name), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
                    typeface.TryGetGlyphTypeface(out _);
                }

                StartupTrace.Log("背景預備：字型完成");
            }
            catch (Exception ex)
            {
                StartupTrace.Log($"背景預備：字型失敗 {ex.GetType().Name}");
            }
        }

        public static void ApplyTitleIcon(System.Windows.Controls.Image target)
        {
            var task = TitleIcon;
            if (task.IsCompletedSuccessfully)
            {
                target.Source = task.Result;
                return;
            }

            task.ContinueWith(
                t =>
                {
                    if (t.IsCompletedSuccessfully)
                    {
                        target.Dispatcher.BeginInvoke(() => target.Source = t.Result);
                    }
                },
                TaskScheduler.Default);
        }
    }
}
