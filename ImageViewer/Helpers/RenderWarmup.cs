using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace ImageViewer.Helpers
{
    internal static class RenderWarmup
    {
        private static readonly TimeSpan MaxLifetime = TimeSpan.FromSeconds(5);
        private static Dispatcher? _dispatcher;
        private static int _started;

        public static void Start()
        {
            if (Interlocked.Exchange(ref _started, 1) != 0)
            {
                return;
            }

            var thread = new Thread(Run)
            {
                IsBackground = true,
                Name = "RenderWarmup"
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        public static void Stop()
        {
            var dispatcher = Volatile.Read(ref _dispatcher);
            if (dispatcher != null && !dispatcher.HasShutdownStarted)
            {
                dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
            }
        }

        private static void Run()
        {
            HwndSource? source = null;
            try
            {
                StartupTrace.Log("繪圖預熱：開始");
                var dispatcher = Dispatcher.CurrentDispatcher;

                var parameters = new HwndSourceParameters("ImageViewerRenderWarmup")
                {
                    PositionX = 0,
                    PositionY = 0,
                    Width = 1,
                    Height = 1,
                    WindowStyle = unchecked((int)WS_POPUP),
                    ExtendedWindowStyle = WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
                };
                source = new HwndSource(parameters);

                int cloak = 1;
                DwmSetWindowAttribute(source.Handle, DWMWA_CLOAK, ref cloak, sizeof(int));

                source.RootVisual = new Border
                {
                    Width = 1,
                    Height = 1,
                    Background = Brushes.Black
                };

                var renderedFrames = 0;
                EventHandler? onRendering = null;
                onRendering = (_, _) =>
                {
                    if (++renderedFrames == 2)
                    {
                        CompositionTarget.Rendering -= onRendering;
                        StartupTrace.Log("繪圖預熱：第一格完成");
                    }
                };
                CompositionTarget.Rendering += onRendering;

                ShowWindow(source.Handle, SW_SHOWNOACTIVATE);
                StartupTrace.Log("繪圖預熱：ShowWindow 完成");

                var lifetime = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
                {
                    Interval = MaxLifetime
                };
                lifetime.Tick += (_, _) =>
                {
                    lifetime.Stop();
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                };
                lifetime.Start();

                Volatile.Write(ref _dispatcher, dispatcher);
                Dispatcher.Run();
            }
            catch (Exception ex)
            {
                StartupTrace.Log($"繪圖預熱失敗：{ex.GetType().Name} {ex.Message}");
            }
            finally
            {
                try
                {
                    source?.Dispose();
                }
                catch
                {
                }

                StartupTrace.Log("繪圖預熱：結束");
            }
        }

        private const uint WS_POPUP = 0x80000000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int SW_SHOWNOACTIVATE = 4;
        private const int DWMWA_CLOAK = 13;

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    }
}
