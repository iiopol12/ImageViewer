using System.Diagnostics;
using System.IO;
using System.Text;

namespace ImageViewer.Helpers
{
    internal static class StartupTrace
    {
        private static readonly TimeSpan Window = TimeSpan.FromSeconds(4);
        private static readonly StringBuilder Buffer = new();
        private static readonly object Gate = new();
        private static DateTime _processStart;
        private static bool _flushed;

        public static readonly bool IsEnabled = DetectEnabled();

        public static bool IsActive => IsEnabled && !_flushed && Elapsed < Window;

        private static string Directory_ => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ImageViewer");

        private static bool DetectEnabled()
        {
            try
            {
                return Environment.GetEnvironmentVariable("IMAGEVIEWER_STARTUP_TRACE") == "1" ||
                       File.Exists(Path.Combine(Directory_, "startup-trace.on"));
            }
            catch
            {
                return false;
            }
        }

        private static TimeSpan Elapsed
        {
            get
            {
                if (_processStart == default)
                {
                    try
                    {
                        _processStart = Process.GetCurrentProcess().StartTime;
                    }
                    catch
                    {
                        _processStart = DateTime.Now;
                    }
                }

                return DateTime.Now - _processStart;
            }
        }

        public static void Log(string message)
        {
            if (!IsActive)
            {
                return;
            }

            lock (Gate)
            {
                Buffer.Append($"{Elapsed.TotalMilliseconds,8:F1} ms  {message}\n");
            }
        }

        public static void Flush()
        {
            lock (Gate)
            {
                if (_flushed)
                {
                    return;
                }

                _flushed = true;
                if (!IsEnabled)
                {
                    return;
                }

                try
                {
                    var directory = Directory_;
                    Directory.CreateDirectory(directory);
                    File.WriteAllText(Path.Combine(directory, "startup-trace.log"), Buffer.ToString(), Encoding.UTF8);
                }
                catch
                {
                }

                Buffer.Clear();
            }
        }
    }
}
