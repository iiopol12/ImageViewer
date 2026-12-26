using System;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ImageViewer.Models;

namespace ImageViewer.Services
{
    public sealed class UpdateService
    {
        private const string LatestReleaseEndpoint =
            "https://api.github.com/repos/iiopol12/ImageViewer/releases/latest";

        private static readonly HttpClient HttpClient = CreateHttpClient();

        public async Task<UpdateInfo?> GetLatestReleaseAsync(CancellationToken cancellationToken = default)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseEndpoint);
            using var response = await HttpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);

            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            var root = document.RootElement;

            var tagName = GetString(root, "tag_name");
            if (!TryParseVersion(tagName, out var version))
            {
                return null;
            }

            var releaseUrl = GetHttpsUri(root, "html_url");
            if (releaseUrl == null)
            {
                return null;
            }

            UpdateAsset? x64Asset = null;
            UpdateAsset? x86Asset = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = GetString(asset, "name");
                    var downloadUrl = GetHttpsUri(asset, "browser_download_url");
                    if (string.IsNullOrWhiteSpace(name) || downloadUrl == null)
                    {
                        continue;
                    }

                    var updateAsset = new UpdateAsset
                    {
                        Name = name,
                        DownloadUrl = downloadUrl
                    };

                    if (name.Contains("x64", StringComparison.OrdinalIgnoreCase))
                    {
                        x64Asset ??= updateAsset;
                    }
                    else if (name.Contains("x86", StringComparison.OrdinalIgnoreCase))
                    {
                        x86Asset ??= updateAsset;
                    }
                }
            }

            DateTimeOffset? publishedAt = null;
            var publishedText = GetString(root, "published_at");
            if (DateTimeOffset.TryParse(publishedText, out var parsedPublishedAt))
            {
                publishedAt = parsedPublishedAt;
            }

            return new UpdateInfo
            {
                Version = version,
                TagName = tagName,
                ReleaseName = GetString(root, "name"),
                ReleaseNotes = GetString(root, "body"),
                PublishedAt = publishedAt,
                ReleaseUrl = releaseUrl,
                X64Asset = x64Asset,
                X86Asset = x86Asset
            };
        }

        public static Version GetCurrentVersion()
        {
            try
            {
                var assembly = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
                var informationalVersion = assembly
                    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                    ?.InformationalVersion;

                if (TryParseVersion(informationalVersion, out var parsed))
                {
                    return parsed;
                }

                return assembly.GetName().Version ?? new Version(0, 0, 0);
            }
            catch
            {
                return new Version(0, 0, 0);
            }
        }

        public static bool IsNewer(UpdateInfo updateInfo, Version currentVersion) =>
            updateInfo.Version.CompareTo(currentVersion) > 0;

        private static HttpClient CreateHttpClient()
        {
            var client = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(10)
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"ImageViewer/{GetCurrentVersion()}");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return client;
        }

        private static string GetString(JsonElement element, string propertyName)
        {
            return element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;
        }

        private static Uri? GetHttpsUri(JsonElement element, string propertyName)
        {
            var value = GetString(element, propertyName);
            return Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
                   string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                ? uri
                : null;
        }

        private static bool TryParseVersion(string? text, out Version version)
        {
            version = new Version(0, 0, 0);
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            var normalized = text.Trim();
            if (normalized.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                normalized = normalized.Substring(1);
            }

            var separatorIndex = normalized.IndexOfAny(new[] { '-', '+' });
            if (separatorIndex >= 0)
            {
                normalized = normalized.Substring(0, separatorIndex);
            }

            if (Version.TryParse(normalized, out var parsedVersion) && parsedVersion != null)
            {
                version = parsedVersion;
                return true;
            }

            return false;
        }
    }
}
