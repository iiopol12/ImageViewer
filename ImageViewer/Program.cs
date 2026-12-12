using ImageViewer.Helpers;
using System.IO;

namespace ImageViewer
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            StartupTrace.Log("Program.Main");
            using var instance = SingleInstance.TryBecomePrimary();
            if (!instance.IsPrimary)
            {
                if (SingleInstance.ForwardToPrimary(args))
                {
                    return 0;
                }

                if (!instance.TryTakeOverAfterPrimaryExit(TimeSpan.FromSeconds(3)) &&
                    SingleInstance.ForwardToPrimary(args))
                {
                    return 0;
                }
            }

            if (Environment.GetEnvironmentVariable("IMAGEVIEWER_SOFTWARE_RENDER") == "1")
            {
                System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
                StartupTrace.Log("診斷：軟體繪圖模式");
            }

            RenderWarmup.Start();
            StartupAssets.Start();

            if (args.Length > 0 && File.Exists(args[0]))
            {
                var box = DisplayInfo.GetLargestScreenPixelSize();
                ImageViewer.Services.ImageService.StartStartupPrefetch(Path.GetFullPath(args[0]), box.Width, box.Height);
                StartupTrace.Log("啟動預解碼開始");
            }

            ImageViewer.Models.AppSettings.BeginStartupLoad();

            var app = new App();
            StartupTrace.Log("App 物件建立");
            app.InitializeComponent();
            StartupTrace.Log("App.xaml 資源載入完成");
            return app.Run();
        }
    }
}
