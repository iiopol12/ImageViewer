using ImageViewer.Helpers;
using ImageViewer.Models;
using ImageViewer.Services;
using ImageViewer.Views;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace ImageViewer
{
    public partial class App : Application
    {
        private CancellationTokenSource? _openRequestCts;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            StartupTrace.Log("App.OnStartup");

            _openRequestCts = new CancellationTokenSource();
            _ = SingleInstance.ListenAsync(OnOpenRequest, _openRequestCts.Token);

            var settings = AppSettings.LoadForStartup();
            StartupTrace.Log("設定載入完成");
            LanguageManager.Instance.Initialize(settings.Language);
            StartupTrace.Log("語言資源載入完成");

            var mainWindow = new MainWindow();
            MainWindow = mainWindow;
            StartupTrace.Log($"MainWindow 建立完成（WindowState={mainWindow.WindowState}，{mainWindow.Width:F0}x{mainWindow.Height:F0}）");

            var hasStartupFile = e.Args.Length > 0 && File.Exists(e.Args[0]);
            StartupTrace.Log(hasStartupFile ? "帶檔案啟動" : "未帶檔案啟動");
            if (hasStartupFile)
            {
                _ = mainWindow.LoadExternalFileAsync(e.Args[0], bringToFront: false);
            }

            mainWindow.PrepareStartupReveal(waitForImage: hasStartupFile);
            StartupTrace.Log("Show()");
            mainWindow.Show();
            StartupTrace.Log("Show() 返回");
            if (StartupTrace.IsEnabled)
            {
                _ = FlushStartupTraceLaterAsync();
            }
            mainWindow.Activate();
            mainWindow.ApplyStartupEnglishInputMode();
        }

        private static async Task FlushStartupTraceLaterAsync()
        {
            await Task.Delay(TimeSpan.FromSeconds(4));
            StartupTrace.Flush();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            StartupTrace.Flush();
            _openRequestCts?.Cancel();
            _openRequestCts?.Dispose();
            base.OnExit(e);
        }

        private void OnOpenRequest(string request)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
            {
                if (MainWindow is not MainWindow mainWindow)
                {
                    return;
                }

                if (request == SingleInstance.ActivateRequest)
                {
                    mainWindow.BringToFront();
                }
                else
                {
                    _ = mainWindow.LoadExternalFileAsync(request);
                }
            }));
        }
    }
}
