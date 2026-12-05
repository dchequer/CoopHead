#if !NET35
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CoopHead.Core.Installer
{
    /// <summary>
    /// Describes one published build of the CoopHead plugin files (the DLLs injected into
    /// BepInEx\plugins\CoopHead). Published as a GitHub Release asset named
    /// <see cref="PluginUpdater.ManifestFileName"/> by the Windows or macOS release script.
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
    /// Fetches published plugin builds from GitHub Releases so the installer exe does not
    /// need to be rebuilt every time the plugin changes.
    /// </summary>
    public sealed class PluginUpdater
    {
        public const string ManifestFileName = "coophead-manifest.json";
        public const string DefaultReleasesBaseUrl = "https://github.com/dchequer/CoopHead/releases";
        public const string DefaultReleasesApiUrl = "https://api.github.com/repos/dchequer/CoopHead/releases";

        public const string BepInExVersion = "5.4.23.6";
        public const string BepInExWinX64ArchiveName = "BepInEx_win_x64_5.4.23.6.zip";
        public const string BepInExWinX64Url = "https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.6/BepInEx_win_x64_5.4.23.6.zip";
        public const string BepInExWinX64Sha256 = "6c57a714a892efb4e9e1fef63d608a3391f30ec984031c465404e4ee381a0755";
        public const long BepInExWinX64Size = 642076;

        public const string BepInExMacOsUniversalArchiveName = "BepInEx_macos_universal_5.4.23.6.zip";
        public const string BepInExMacOsUniversalUrl = "https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.6/BepInEx_macos_universal_5.4.23.6.zip";
        public const string BepInExMacOsUniversalSha256 = "2e711e21f6570da964fce4654b1976500dbe043f61778bce0008500078564638";

        public static readonly string[] RequiredFiles = { "CoopHead.Plugin.dll", "CoopHead.Core.dll" };

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        };

        private readonly HttpClient _http;
        private readonly string _releasesBaseUrl;
        private readonly string _releasesApiUrl;

        public PluginUpdater(HttpClient http, string releasesBaseUrl = DefaultReleasesBaseUrl,
            string releasesApiUrl = DefaultReleasesApiUrl)
        {
            _http = http;
            _releasesBaseUrl = releasesBaseUrl.TrimEnd('/');
            _releasesApiUrl = releasesApiUrl.TrimEnd('/');
        }

        public static HttpClient CreateDefaultHttpClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("CoopHeadInstaller");
            return client;
        }

        /// <summary>
        /// Downloads and validates the manifest of the latest published release. With
        /// <paramref name="includePrereleases"/> (beta channel) it is the newest installable release, GitHub
        /// pre-releases included; GitHub's "latest" never points at a pre-release.
        /// </summary>
        public async Task<UpdateManifest> FetchLatestManifestAsync(bool includePrereleases = false, CancellationToken ct = default)
        {
            if (includePrereleases)
            {
                IReadOnlyList<string> tags = await ListPublishedVersionTagsAsync(includePrereleases: true, includeAlpha: false, ct).ConfigureAwait(false);
                if (tags.Count > 0)
                {
                    return await FetchManifestForTagAsync(tags[0], ct).ConfigureAwait(false);
                }
            }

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

        /// <summary>Fetches the manifest for one published vX.Y.Z or alpha-* release.</summary>
        public async Task<UpdateManifest> FetchManifestForTagAsync(string tag, CancellationToken ct = default)
        {
            if (!IsInstallableTag(tag, includeAlpha: true))
            {
                throw new ArgumentException("Release tag must look like v0.1.5 or alpha-feature.", nameof(tag));
            }
            string url = _releasesBaseUrl + "/download/" + Uri.EscapeDataString(tag) + "/" + ManifestFileName;
            using HttpResponseMessage response = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"CoopHead {tag} is not available ({(int)response.StatusCode}).");
            }
            UpdateManifest manifest = ParseManifest(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (!string.Equals(manifest.Tag, tag, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Release {tag} contains a manifest for {manifest.Tag}.");
            }
            return manifest;
        }

        public const string InstallerFileName = "CoopHeadInstaller.exe";
        public const string MacLauncherZipFileName = "CoopHead.app.zip";
        public const string MacLauncherDmgFileName = "CoopHead-macOS.dmg";
        public const string LinuxAppImageFileName = "CoopHead-linux-x64.AppImage";

        /// <summary>The launcher exe attached to the latest release: where to get it and its SHA-256.</summary>
        public sealed class InstallerAsset
        {
            public string Tag { get; set; } = string.Empty;
            public string Sha256 { get; set; } = string.Empty;
            public string DownloadUrl { get; set; } = string.Empty;
        }

        /// <summary>
        /// Finds CoopHeadInstaller.exe on the latest release (GitHub API). Releases re-attach the previous
        /// launcher byte-for-byte when it didn't change, so comparing SHA-256 (not version numbers) tells
        /// whether the running launcher is outdated. Returns null when the release has no launcher or digest.
        /// </summary>
        public Task<InstallerAsset?> FetchLatestInstallerAsync(bool includePrereleases = false, CancellationToken ct = default) =>
            FetchLatestInstallerAsync(InstallerFileName, includePrereleases, ct);

        public async Task<InstallerAsset?> FetchLatestInstallerAsync(string assetFileName, bool includePrereleases = false, CancellationToken ct = default)
        {
            using HttpResponseMessage listResponse = await _http.GetAsync(_releasesApiUrl + "?per_page=30", ct).ConfigureAwait(false);
            if (listResponse.IsSuccessStatusCode)
            {
                using JsonDocument list = JsonDocument.Parse(await listResponse.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                if (list.RootElement.ValueKind != JsonValueKind.Array)
                {
                    return null;
                }
                InstallerAsset? best = null;
                Version? bestVersion = null;
                foreach (JsonElement candidate in list.RootElement.EnumerateArray())
                {
                    if (candidate.TryGetProperty("draft", out JsonElement draft) && draft.GetBoolean())
                    {
                        continue;
                    }
                    if (!includePrereleases &&
                        candidate.TryGetProperty("prerelease", out JsonElement pre) &&
                        pre.GetBoolean())
                    {
                        continue;
                    }
                    InstallerAsset? asset = ParseInstallerAsset(candidate, assetFileName);
                    if (asset != null &&
                        TryParseLauncherReleaseVersion(asset.Tag, out Version? v) &&
                        v != null &&
                        (bestVersion == null || v > bestVersion))
                    {
                        best = asset;
                        bestVersion = v;
                    }
                }
                return best;
            }

            if (includePrereleases)
            {
                return null;
            }

            using HttpResponseMessage response = await _http.GetAsync(_releasesApiUrl + "/latest", ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }
            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            return ParseInstallerAsset(document.RootElement, assetFileName);
        }

        private static InstallerAsset? ParseInstallerAsset(JsonElement release, string assetFileName)
        {
            string tag = release.TryGetProperty("tag_name", out JsonElement t) ? t.GetString() ?? string.Empty : string.Empty;
            if (!release.TryGetProperty("assets", out JsonElement assets) || assets.ValueKind != JsonValueKind.Array)
            {
                return null;
            }
            foreach (JsonElement asset in assets.EnumerateArray())
            {
                if (asset.GetProperty("name").GetString() != assetFileName)
                {
                    continue;
                }
                string digest = asset.TryGetProperty("digest", out JsonElement d) && d.ValueKind == JsonValueKind.String ? d.GetString() ?? string.Empty : string.Empty;
                if (!digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
                return new InstallerAsset
                {
                    Tag = tag,
                    Sha256 = digest.Substring("sha256:".Length).ToLowerInvariant(),
                    DownloadUrl = asset.GetProperty("browser_download_url").GetString() ?? string.Empty
                };
            }
            return null;
        }

        /// <summary>Downloads the launcher exe and checks it against the release digest.</summary>
        public async Task<byte[]> DownloadInstallerAsync(InstallerAsset asset, CancellationToken ct = default)
        {
            byte[] bytes = await _http.GetByteArrayAsync(asset.DownloadUrl, ct).ConfigureAwait(false);
            string actual = ComputeSha256(bytes);
            if (!string.Equals(actual, asset.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Downloaded launcher failed its SHA-256 check.");
            }
            return bytes;
        }

        /// <summary>
        /// Lists published versions with a complete plugin payload, newest first. Pre-releases (beta
        /// channel) are only included with <paramref name="includePrereleases"/>; drafts never are.
        /// </summary>
        public Task<IReadOnlyList<string>> ListPublishedVersionTagsAsync(bool includePrereleases = false, CancellationToken ct = default) =>
            ListPublishedVersionTagsAsync(includePrereleases, includeAlpha: false, ct);

        /// <summary>
        /// Lists published vX.Y.Z releases (newest first) followed by active alpha-* feature builds
        /// (newest published first) when <paramref name="includeAlpha"/> is true.
        /// </summary>
        public async Task<IReadOnlyList<string>> ListPublishedVersionTagsAsync(bool includePrereleases, bool includeAlpha, CancellationToken ct = default)
        {
            var versionTags = new HashSet<string>(StringComparer.Ordinal);
            var alphaEntries = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
            for (int page = 1; page <= 10; page++)
            {
                string url = $"{_releasesApiUrl}?per_page=100&page={page}";
                using HttpResponseMessage response = await _http.GetAsync(url, ct).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                JsonElement releases = document.RootElement;
                if (releases.ValueKind != JsonValueKind.Array)
                {
                    throw new InvalidDataException("GitHub returned an invalid release list.");
                }
                foreach (JsonElement release in releases.EnumerateArray())
                {
                    if (release.GetProperty("draft").GetBoolean())
                    {
                        continue;
                    }
                    string? tag = release.GetProperty("tag_name").GetString();
                    if (string.IsNullOrEmpty(tag))
                    {
                        continue;
                    }

                    bool isVersion = IsPublishedVersionTag(tag);
                    bool isAlpha = includeAlpha && IsAlphaTag(tag);
                    if (!isVersion && !isAlpha)
                    {
                        continue;
                    }
                    if (isVersion && !includePrereleases && release.GetProperty("prerelease").GetBoolean())
                    {
                        continue;
                    }

                    var assetNames = release.GetProperty("assets").EnumerateArray()
                        .Select(asset => asset.GetProperty("name").GetString())
                        .ToHashSet(StringComparer.Ordinal);
                    if (!assetNames.Contains(ManifestFileName) || !RequiredFiles.All(assetNames.Contains))
                    {
                        continue;
                    }

                    if (isVersion)
                    {
                        versionTags.Add(tag);
                    }
                    else
                    {
                        DateTimeOffset publishedAt = DateTimeOffset.MinValue;
                        if (release.TryGetProperty("published_at", out JsonElement pub) && pub.ValueKind == JsonValueKind.String)
                        {
                            DateTimeOffset.TryParse(pub.GetString(), out publishedAt);
                        }
                        if (!alphaEntries.TryGetValue(tag, out DateTimeOffset existing) || publishedAt > existing)
                        {
                            alphaEntries[tag] = publishedAt;
                        }
                    }
                }
                if (releases.GetArrayLength() < 100)
                {
                    break;
                }
            }

            var result = new List<string>(versionTags.OrderByDescending(tag => Version.Parse(tag.Substring(1))));
            result.AddRange(alphaEntries
                .OrderByDescending(kvp => kvp.Value)
                .ThenBy(kvp => kvp.Key, StringComparer.Ordinal)
                .Select(kvp => kvp.Key));
            return result;
        }

        public static bool IsPublishedVersionTag(string tag) =>
            !string.IsNullOrEmpty(tag) &&
            Regex.IsMatch(tag, @"^v[0-9]+\.[0-9]+\.[0-9]+$", RegexOptions.CultureInvariant) &&
            Version.TryParse(tag.Substring(1), out _);

        public static bool IsAlphaTag(string tag) =>
            !string.IsNullOrEmpty(tag) &&
            Regex.IsMatch(tag, @"^alpha-[a-z0-9][a-z0-9._-]{0,63}$", RegexOptions.CultureInvariant);

        public static bool IsInstallableTag(string tag, bool includeAlpha = false) =>
            IsPublishedVersionTag(tag) || (includeAlpha && IsAlphaTag(tag));

        public static bool TryParseLauncherReleaseVersion(string tag, out Version? version)
        {
            version = null;
            if (string.IsNullOrWhiteSpace(tag))
            {
                return false;
            }
            Match m = Regex.Match(tag, @"^(?:launcher-)?v([0-9]+\.[0-9]+\.[0-9]+)$", RegexOptions.CultureInvariant);
            return m.Success && Version.TryParse(m.Groups[1].Value, out version);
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

        public static string GetDefaultBepInExCacheDirectory()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData))
            {
                localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? Path.GetTempPath();
            }
            return Path.Combine(localAppData, "CoopHead", "cache");
        }

        /// <summary>
        /// Returns verified BepInEx 5.4.23.6 (win-x64) archive bytes from <paramref name="cacheDirectory"/>
        /// when its SHA-256 matches, or downloads from GitHub, verifies SHA-256, and writes the cache atomically.
        /// </summary>
        public Task<byte[]> DownloadAndVerifyBepInExAsync(string? cacheDirectory = null, CancellationToken ct = default) =>
            DownloadAndVerifyBepInExAsync(PlatformDrivers.WindowsBepInEx, cacheDirectory, ct);

        public Task<byte[]> DownloadAndVerifyBepInExAsync(
            BepInExPackageSpec spec,
            string? cacheDirectory = null,
            CancellationToken ct = default) =>
            DownloadAndVerifyBepInExAsync(
                cacheDirectory,
                spec.DownloadUrl,
                spec.ExpectedSha256,
                spec.ExpectedSize,
                spec.ArchiveName,
                ct);

        internal Task<byte[]> DownloadAndVerifyBepInExAsync(
            string? cacheDirectory,
            string url,
            string expectedSha256,
            long expectedSize = 0,
            CancellationToken ct = default) =>
            DownloadAndVerifyBepInExAsync(cacheDirectory, url, expectedSha256, expectedSize, BepInExWinX64ArchiveName, ct);

        internal async Task<byte[]> DownloadAndVerifyBepInExAsync(
            string? cacheDirectory,
            string url,
            string expectedSha256,
            long expectedSize,
            string archiveName,
            CancellationToken ct = default)
        {
            string resolvedCacheDir = string.IsNullOrWhiteSpace(cacheDirectory)
                ? GetDefaultBepInExCacheDirectory()
                : cacheDirectory;
            string cachePath = Path.Combine(resolvedCacheDir, archiveName);

            if (File.Exists(cachePath))
            {
                try
                {
                    byte[] cached = await File.ReadAllBytesAsync(cachePath, ct).ConfigureAwait(false);
                    if ((expectedSize <= 0 || cached.LongLength == expectedSize) &&
                        string.Equals(ComputeSha256(cached), expectedSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        return cached;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    // Corrupt or unreadable cache entry: ignore and re-download.
                }
            }

            using HttpResponseMessage response = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException(
                    $"Could not download {archiveName} ({(int)response.StatusCode}).");
            }
            byte[] bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);

            if (expectedSize > 0 && bytes.LongLength != expectedSize)
            {
                throw new InvalidDataException(
                    $"{archiveName}: size mismatch (expected {expectedSize}, got {bytes.LongLength}).");
            }
            string actualHash = ComputeSha256(bytes);
            if (!string.Equals(actualHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"{archiveName}: SHA-256 mismatch, download is corrupt or was tampered with.");
            }

            try
            {
                Directory.CreateDirectory(resolvedCacheDir);
                string tempPath = Path.Combine(
                    resolvedCacheDir,
                    $"{archiveName}.{Guid.NewGuid():N}.tmp");
                try
                {
                    await File.WriteAllBytesAsync(tempPath, bytes, ct).ConfigureAwait(false);
                    File.Move(tempPath, cachePath, overwrite: true);
                }
                finally
                {
                    if (File.Exists(tempPath))
                    {
                        try { File.Delete(tempPath); } catch { }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Cache persistence is best-effort.
            }

            return bytes;
        }

        public static UpdateManifest ParseManifest(string json)
        {
            UpdateManifest? manifest = JsonSerializer.Deserialize(json, CoopHeadJsonContext.Default.UpdateManifest);
            if (manifest == null)
            {
                throw new InvalidDataException("Update manifest is empty.");
            }
            Validate(manifest);
            return manifest;
        }

        public static string SerializeManifest(UpdateManifest manifest) =>
            JsonSerializer.Serialize(manifest, CoopHeadJsonContext.Default.UpdateManifest);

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

        /// <summary>
        /// Label shown in the launcher: just the release version, e.g. "0.1.1". Older builds published as
        /// "0.1.0+20261128.0202.9592879" are trimmed to "0.1.0". Date and commit live in tooltips only.
        /// </summary>
        public static string FormatBuildLabel(UpdateManifest manifest) =>
            IsAlphaTag(manifest.Tag) ? manifest.Tag : TrimBuildMetadata(manifest.Version);

        public static string FormatPrefixedLabel(UpdateManifest manifest) =>
            IsAlphaTag(manifest.Tag) ? manifest.Tag : "v" + TrimBuildMetadata(manifest.Version);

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

    [JsonSourceGenerationOptions(
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        WriteIndented = true)]
    [JsonSerializable(typeof(UpdateManifest))]
    internal sealed partial class CoopHeadJsonContext : JsonSerializerContext
    {
    }
}
#endif
