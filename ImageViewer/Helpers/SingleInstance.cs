using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace ImageViewer.Helpers
{
    internal sealed class SingleInstance : IDisposable
    {
        private const string MutexName = "Local\\ImageViewer.SingleInstance.v1";
        private const string PipeName = "ImageViewer.OpenRequest.v1";

        internal const string ActivateRequest = "|activate|";

        private const int ASFW_ANY = -1;
        private static readonly TimeSpan ForwardTimeout = TimeSpan.FromSeconds(5);

        private Mutex? _mutex;

        public bool IsPrimary { get; private set; }

        private SingleInstance()
        {
        }

        public static SingleInstance TryBecomePrimary()
        {
            var instance = new SingleInstance();
            try
            {
                instance._mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
                instance.IsPrimary = createdNew;
            }
            catch (UnauthorizedAccessException)
            {
            }
            catch (WaitHandleCannotBeOpenedException)
            {
            }

            return instance;
        }

        public bool TryTakeOverAfterPrimaryExit(TimeSpan timeout)
        {
            if (IsPrimary || _mutex == null)
            {
                return IsPrimary;
            }

            try
            {
                IsPrimary = _mutex.WaitOne(timeout);
            }
            catch (AbandonedMutexException)
            {
                IsPrimary = true;
            }

            return IsPrimary;
        }

        public static bool ForwardToPrimary(string[] args)
        {
            var request = BuildRequest(args);

            AllowSetForegroundWindow(ASFW_ANY);

            var deadline = DateTime.UtcNow + ForwardTimeout;
            do
            {
                try
                {
                    using var client = new NamedPipeClientStream(
                        ".",
                        PipeName,
                        PipeDirection.Out,
                        PipeOptions.CurrentUserOnly);

                    var remaining = (int)Math.Clamp((deadline - DateTime.UtcNow).TotalMilliseconds, 50, 500);
                    client.Connect(remaining);

                    using var writer = new StreamWriter(client, new UTF8Encoding(false));
                    writer.WriteLine(request);
                    writer.Flush();
                    return true;
                }
                catch (TimeoutException)
                {
                }
                catch (IOException)
                {
                    Thread.Sleep(30);
                }
                catch (UnauthorizedAccessException)
                {
                    return false;
                }
            }
            while (DateTime.UtcNow < deadline);

            return false;
        }

        public static async Task ListenAsync(Action<string> onRequest, CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                NamedPipeServerStream? server = null;
                try
                {
                    server = new NamedPipeServerStream(
                        PipeName,
                        PipeDirection.In,
                        NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                    await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);

                    var connected = server;
                    server = null;
                    _ = ReadRequestAsync(connected, onRequest, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (Exception)
                {
                    try
                    {
                        await Task.Delay(100, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }
                finally
                {
                    server?.Dispose();
                }
            }
        }

        private static async Task ReadRequestAsync(
            NamedPipeServerStream server,
            Action<string> onRequest,
            CancellationToken cancellationToken)
        {
            try
            {
                using (server)
                using (var reader = new StreamReader(server, Encoding.UTF8))
                {
                    var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        onRequest(line.Trim());
                    }
                }
            }
            catch (Exception)
            {
            }
        }

        private static string BuildRequest(string[] args)
        {
            if (args.Length == 0 || string.IsNullOrWhiteSpace(args[0]))
            {
                return ActivateRequest;
            }

            try
            {
                return Path.GetFullPath(args[0]);
            }
            catch (Exception)
            {
                return ActivateRequest;
            }
        }

        public void Dispose()
        {
            if (_mutex == null)
            {
                return;
            }

            if (IsPrimary)
            {
                try
                {
                    _mutex.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                }
            }

            _mutex.Dispose();
            _mutex = null;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AllowSetForegroundWindow(int dwProcessId);
    }
}
