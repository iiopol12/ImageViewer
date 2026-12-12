using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ImageViewer.Models;

namespace ImageViewer.Services
{
    public class LocalSendService
    {
        public record ShareResult(bool Success, string? ErrorMessage, int SentCount, int SkippedMissing);

        private string? _cachedCliPath;
        private readonly AppSettings? _settings;

        public LocalSendService(AppSettings? settings = null)
        {
            _settings = settings;
        }

        public async Task<ShareResult> SendAsync(IEnumerable<string> filePaths, CancellationToken cancellationToken = default)
        {
            var fileList = filePaths
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var existingFiles = fileList.Where(File.Exists).ToList();
            var skippedMissing = fileList.Count - existingFiles.Count;

            if (existingFiles.Count == 0)
            {
                return new ShareResult(false, "沒有可傳送的檔案", 0, skippedMissing);
            }

            var preferredPath = _settings?.LocalSendPath;

            var guiPath = ResolveGuiPath(preferredPath);
            if (!string.IsNullOrWhiteSpace(guiPath) && TrySendViaGui(guiPath, existingFiles))
            {
                return new ShareResult(true, null, existingFiles.Count, skippedMissing);
            }

            return new ShareResult(false, "未找到 LocalSend GUI/協議，可在設定中指定路徑或安裝 LocalSend。", 0, skippedMissing);
        }

        private string? ResolveGuiPath(string? preferredPath)
        {
            if (!string.IsNullOrWhiteSpace(preferredPath) && File.Exists(preferredPath))
            {
                return preferredPath;
            }

            foreach (var candidate in EnumerateCliCandidates())
            {
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            return null;
        }

        private IEnumerable<string> EnumerateCliCandidates()
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

            var known = new[]
            {
                Path.Combine(localAppData, "Programs", "LocalSend", "localsend_app.exe"),
                Path.Combine(programFiles, "LocalSend", "localsend_app.exe"),
                Path.Combine(programFilesX86, "LocalSend", "localsend_app.exe")
            };

            foreach (var path in known)
            {
                yield return path;
            }

        }

        private bool TrySendViaGui(string guiPath, IEnumerable<string> files)
        {
            try
            {
                var startInfo = new ProcessStartInfo(guiPath)
                {
                    UseShellExecute = true
                };

                foreach (var file in files)
                {
                    startInfo.ArgumentList.Add(file);
                }

                Process.Start(startInfo);
                return true;
            }
            catch
            {
                return false;
            }
        }

    }
}
