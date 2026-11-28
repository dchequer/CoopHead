#if !NET35
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CoopHead.Core.Installer
{
    /// <summary>
    /// Describes one published build of the CoopHead plugin files (the DLLs injected into
    /// BepInEx\plugins\CoopHead). Published as a GitHub Release asset named
    /// <see cref="PluginUpdater.ManifestFileName"/> by scripts\publish-update.ps1.
    /// </summary>
    public sealed class UpdateManifest
    {
        public string Version { get; set; } = string.Empty;
        public string Tag { get; set; } = string.Empty;
        public string Commit { get; set; } = string.Empty;
        public DateTime PublishedUtc { get; set; }
        public List<UpdateFile> Files { get; set; } = new List<UpdateFile>();
    }

    public sealed class UpdateFile
    {
        public string Name { get; set; } = string.Empty;
        public string Sha256 { get; set; } = string.Empty;
        public long Size { get; set; }
    }

    /// <summary>
    /// Fetches the latest plugin build from GitHub Releases so the installer exe does not
    /// need to be rebuilt every time the plugin changes.
    /// </summary>
    public sealed class PluginUpdater
    {
        public const string ManifestFileName = "coophead-manifest.json";
        public const string DefaultReleasesBaseUrl = "https://github.com/dchequer/CoopHead/releases";

        public static readonly string[] RequiredFiles = { "CoopHead.Plugin.dll", "CoopHead.Core.dll" };

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        };

        private readonly HttpClient _http;
        private readonly string _releasesBaseUrl;

        public PluginUpdater(HttpClient http, string releasesBaseUrl = DefaultReleasesBaseUrl)
        {
            _http = http;
            _releasesBaseUrl = releasesBaseUrl.TrimEnd('/');
        }

        public static HttpClient CreateDefaultHttpClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("CoopHeadInstaller");
            return client;
        }

        /// <summary>Downloads and validates the manifest of the latest published release.</summary>
        public async Task<UpdateManifest> FetchLatestManifestAsync(CancellationToken ct = default)
        {
            string url = _releasesBaseUrl + "/latest/download/" + ManifestFileName;
            using HttpResponseMessage response = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"No published CoopHead update found ({(int)response.StatusCode}).");
            }
            string json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            UpdateManifest manifest = ParseManifest(json);
            return manifest;
        }

        /// <summary>Downloads every file listed in the manifest and verifies size + SHA-256.</summary>
        public async Task<Dictionary<string, byte[]>> DownloadFilesAsync(
            UpdateManifest manifest,
            Action<int, string>? onProgress = null,
            CancellationToken ct = default)
        {
            var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < manifest.Files.Count; i++)
            {
                UpdateFile file = manifest.Files[i];
                onProgress?.Invoke(i, $"Downloading {file.Name}...");
                string url = _releasesBaseUrl + "/download/" + Uri.EscapeDataString(manifest.Tag) + "/" + Uri.EscapeDataString(file.Name);
                byte[] bytes = await _http.GetByteArrayAsync(url, ct).ConfigureAwait(false);

                if (file.Size > 0 && bytes.LongLength != file.Size)
                {
                    throw new InvalidDataException($"{file.Name}: size mismatch (expected {file.Size}, got {bytes.LongLength}).");
                }
                string actualHash = ComputeSha256(bytes);
                if (!string.Equals(actualHash, file.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"{file.Name}: SHA-256 mismatch, download is corrupt or was tampered with.");
                }
                result[file.Name] = bytes;
            }
            return result;
        }

        public static UpdateManifest ParseManifest(string json)
        {
            UpdateManifest? manifest = JsonSerializer.Deserialize<UpdateManifest>(json, JsonOptions);
            if (manifest == null)
            {
                throw new InvalidDataException("Update manifest is empty.");
            }
            Validate(manifest);
            return manifest;
        }

        public static string SerializeManifest(UpdateManifest manifest) => JsonSerializer.Serialize(manifest, JsonOptions);

        public static void Validate(UpdateManifest manifest)
        {
            if (string.IsNullOrWhiteSpace(manifest.Version) || string.IsNullOrWhiteSpace(manifest.Tag))
            {
                throw new InvalidDataException("Update manifest is missing version/tag.");
            }
            if (manifest.Files.Count == 0)
            {
                throw new InvalidDataException("Update manifest lists no files.");
            }
            foreach (UpdateFile file in manifest.Files)
            {
                if (!IsSafeFileName(file.Name))
                {
                    throw new InvalidDataException("Unsafe file name in update manifest: " + file.Name);
                }
                if (string.IsNullOrWhiteSpace(file.Sha256) || file.Sha256.Length != 64)
                {
                    throw new InvalidDataException("Invalid SHA-256 for " + file.Name);
                }
            }
            foreach (string required in RequiredFiles)
            {
                if (!manifest.Files.Any(f => string.Equals(f.Name, required, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new InvalidDataException("Update manifest is missing required file " + required);
                }
            }
        }

        /// <summary>
        /// True when every file in the manifest already exists in the plugin folder with the same hash.
        /// </summary>
        public static bool IsInstalledUpToDate(string cupheadDir, UpdateManifest manifest)
        {
            string pluginDir = ModInstaller.GetPluginDirectory(cupheadDir);
            foreach (UpdateFile file in manifest.Files)
            {
                string path = Path.Combine(pluginDir, file.Name);
                if (!File.Exists(path))
                {
                    return false;
                }
                string hash = ComputeSha256(File.ReadAllBytes(path));
                if (!string.Equals(hash, file.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>Short human label for a build, e.g. "0.1.0 · Nov 28, 2026" (drops the +date.commit metadata).</summary>
        public static string FormatBuildLabel(UpdateManifest manifest)
        {
            string baseVersion = TrimBuildMetadata(manifest.Version);
            if (manifest.PublishedUtc == default)
            {
                return baseVersion;
            }
            DateTime local = DateTime.SpecifyKind(manifest.PublishedUtc, DateTimeKind.Utc).ToLocalTime();
            return baseVersion + " · " + local.ToString("MMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture);
        }

        public static string TrimBuildMetadata(string version)
        {
            if (string.IsNullOrEmpty(version))
            {
                return string.Empty;
            }
            int plus = version.IndexOf('+');
            return plus >= 0 ? version.Substring(0, plus) : version;
        }

        public static string ComputeSha256(byte[] bytes)
        {
            using SHA256 sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(bytes)).ToLowerInvariant();
        }

        internal static bool IsSafeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name == "." || name == "..")
            {
                return false;
            }
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('/') || name.Contains('\\'))
            {
                return false;
            }
            string ext = Path.GetExtension(name).ToLowerInvariant();
            return ext == ".dll" || ext == ".pdb" || ext == ".json" || ext == ".txt";
        }
    }
}
#endif
