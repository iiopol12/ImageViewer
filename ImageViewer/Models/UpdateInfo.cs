using System;

namespace ImageViewer.Models
{
    public sealed class UpdateAsset
    {
        public string Name { get; init; } = string.Empty;

        public Uri DownloadUrl { get; init; } = new Uri("https://github.com/iiopol12/ImageViewer/releases");
    }

    public sealed class UpdateInfo
    {
        public Version Version { get; init; } = new Version(0, 0, 0);

        public string TagName { get; init; } = string.Empty;

        public string ReleaseName { get; init; } = string.Empty;

        public string ReleaseNotes { get; init; } = string.Empty;

        public DateTimeOffset? PublishedAt { get; init; }

        public Uri ReleaseUrl { get; init; } = new Uri("https://github.com/iiopol12/ImageViewer/releases");

        public UpdateAsset? X64Asset { get; init; }

        public UpdateAsset? X86Asset { get; init; }
    }
}
