using System.Net;
using System.Text;
using CoopHead.Core.Installer;
using Xunit;

namespace CoopHead.Tests
{
    public class PluginUpdaterTests
    {
        private const string Base = "https://example.test/owner/repo/releases";
        private const string Api = "https://example.test/api/releases";

        private sealed class FakeHandler : HttpMessageHandler
        {
            public readonly Dictionary<string, byte[]> Routes = new Dictionary<string, byte[]>();
            public readonly List<string> Requested = new List<string>();

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string url = request.RequestUri!.ToString();
                Requested.Add(url);
                if (Routes.TryGetValue(url, out byte[]? body))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
        }

        private static (FakeHandler handler, UpdateManifest manifest) BuildRelease(string tag, byte[] plugin, byte[] core)
        {
            var manifest = new UpdateManifest
            {
                Version = "0.1.0+test",
                Tag = tag,
                Commit = "abc1234",
                PublishedUtc = DateTime.UtcNow,
                Files =
                {
                    new UpdateFile { Name = "CoopHead.Plugin.dll", Sha256 = PluginUpdater.ComputeSha256(plugin), Size = plugin.Length },
                    new UpdateFile { Name = "CoopHead.Core.dll", Sha256 = PluginUpdater.ComputeSha256(core), Size = core.Length }
                }
            };
            var handler = new FakeHandler();
            handler.Routes[$"{Base}/latest/download/{PluginUpdater.ManifestFileName}"] = Encoding.UTF8.GetBytes(PluginUpdater.SerializeManifest(manifest));
            handler.Routes[$"{Base}/download/{tag}/CoopHead.Plugin.dll"] = plugin;
            handler.Routes[$"{Base}/download/{tag}/CoopHead.Core.dll"] = core;
            return (handler, manifest);
        }

        [Fact]
        public async Task FetchAndDownload_VerifiesHashesAndUsesTaggedUrls()
        {
            byte[] plugin = Encoding.UTF8.GetBytes("plugin-v2");
            byte[] core = Encoding.UTF8.GetBytes("core-v2");
            var (handler, _) = BuildRelease("plugin-v0.1.0-1", plugin, core);
            var updater = new PluginUpdater(new HttpClient(handler), Base);

            UpdateManifest manifest = await updater.FetchLatestManifestAsync();
            Assert.Equal("plugin-v0.1.0-1", manifest.Tag);

            Dictionary<string, byte[]> files = await updater.DownloadFilesAsync(manifest);
            Assert.Equal(plugin, files["CoopHead.Plugin.dll"]);
            Assert.Equal(core, files["CoopHead.Core.dll"]);
            Assert.Contains($"{Base}/download/plugin-v0.1.0-1/CoopHead.Plugin.dll", handler.Requested);
        }

        [Fact]
        public async Task Download_RejectsTamperedFile()
        {
            var (handler, manifest) = BuildRelease("t1", Encoding.UTF8.GetBytes("plugin"), Encoding.UTF8.GetBytes("core"));
            handler.Routes[$"{Base}/download/t1/CoopHead.Core.dll"] = Encoding.UTF8.GetBytes("evil");
            var updater = new PluginUpdater(new HttpClient(handler), Base);

            await Assert.ThrowsAsync<InvalidDataException>(() => updater.DownloadFilesAsync(manifest));
        }

        [Fact]
        public async Task Fetch_ThrowsWhenNoReleasePublished()
        {
            var updater = new PluginUpdater(new HttpClient(new FakeHandler()), Base);
            await Assert.ThrowsAsync<InvalidOperationException>(() => updater.FetchLatestManifestAsync());
        }

        [Fact]
        public async Task ListPublishedVersions_BetaChannelIncludesPrereleasesButNotDrafts()
        {
            var handler = new FakeHandler();
            handler.Routes[Api + "?per_page=100&page=1"] = Encoding.UTF8.GetBytes("""
                [
                  {"tag_name":"v0.2.1","draft":true,"prerelease":true,"assets":[{"name":"coophead-manifest.json"},{"name":"CoopHead.Plugin.dll"},{"name":"CoopHead.Core.dll"}]},
                  {"tag_name":"v0.2.0","draft":false,"prerelease":true,"assets":[{"name":"coophead-manifest.json"},{"name":"CoopHead.Plugin.dll"},{"name":"CoopHead.Core.dll"}]},
                  {"tag_name":"v0.1.9","draft":false,"prerelease":false,"assets":[{"name":"coophead-manifest.json"},{"name":"CoopHead.Plugin.dll"},{"name":"CoopHead.Core.dll"}]}
                ]
                """);
            var updater = new PluginUpdater(new HttpClient(handler), Base, Api);

            Assert.Equal(new[] { "v0.1.9" }, await updater.ListPublishedVersionTagsAsync());
            Assert.Equal(new[] { "v0.2.0", "v0.1.9" }, await updater.ListPublishedVersionTagsAsync(includePrereleases: true));
        }

        [Fact]
        public async Task LatestManifest_BetaChannelPicksNewestPrerelease()
        {
            var handler = new FakeHandler();
            handler.Routes[Api + "?per_page=100&page=1"] = Encoding.UTF8.GetBytes("""
                [
                  {"tag_name":"v0.2.0","draft":false,"prerelease":true,"assets":[{"name":"coophead-manifest.json"},{"name":"CoopHead.Plugin.dll"},{"name":"CoopHead.Core.dll"}]},
                  {"tag_name":"v0.1.9","draft":false,"prerelease":false,"assets":[{"name":"coophead-manifest.json"},{"name":"CoopHead.Plugin.dll"},{"name":"CoopHead.Core.dll"}]}
                ]
                """);
            (FakeHandler beta, UpdateManifest betaManifest) = BuildRelease("v0.2.0", new byte[] { 1 }, new byte[] { 2 });
            handler.Routes[Base + "/download/v0.2.0/" + PluginUpdater.ManifestFileName] =
                Encoding.UTF8.GetBytes(PluginUpdater.SerializeManifest(betaManifest));
            var updater = new PluginUpdater(new HttpClient(handler), Base, Api);

            UpdateManifest manifest = await updater.FetchLatestManifestAsync(includePrereleases: true);

            Assert.Equal("v0.2.0", manifest.Tag);
        }

        [Fact]
        public async Task LatestInstaller_BetaChannelPicksNewestPublishedRelease()
        {
            byte[] exe = Encoding.UTF8.GetBytes("beta launcher");
            string sha = PluginUpdater.ComputeSha256(exe);
            var handler = new FakeHandler();
            handler.Routes[Api + "?per_page=30"] = Encoding.UTF8.GetBytes(
                "[" +
                "{\"tag_name\":\"v0.2.1\",\"draft\":true,\"assets\":[{\"name\":\"CoopHeadInstaller.exe\",\"digest\":\"sha256:" + new string('b', 64) + "\",\"browser_download_url\":\"https://dl.test/draft\"}]}," +
                "{\"tag_name\":\"v0.2.0\",\"draft\":false,\"prerelease\":true,\"assets\":[{\"name\":\"CoopHeadInstaller.exe\",\"digest\":\"sha256:" + sha + "\",\"browser_download_url\":\"https://dl.test/beta\"}]}," +
                "{\"tag_name\":\"v0.1.9\",\"draft\":false,\"prerelease\":false,\"assets\":[{\"name\":\"CoopHeadInstaller.exe\",\"digest\":\"sha256:" + new string('c', 64) + "\",\"browser_download_url\":\"https://dl.test/stable\"}]}" +
                "]");
            var updater = new PluginUpdater(new HttpClient(handler), Base, Api);

            PluginUpdater.InstallerAsset? asset = await updater.FetchLatestInstallerAsync(includePrereleases: true);

            Assert.NotNull(asset);
            Assert.Equal("v0.2.0", asset!.Tag);
            Assert.Equal("https://dl.test/beta", asset.DownloadUrl);
        }

        [Fact]
        public async Task LatestInstaller_ReadsDigestAndDownloadVerifiesIt()
        {
            byte[] exe = Encoding.UTF8.GetBytes("new launcher bytes");
            string sha = PluginUpdater.ComputeSha256(exe);
            var handler = new FakeHandler();
            handler.Routes[Api + "/latest"] = Encoding.UTF8.GetBytes(
                "{\"tag_name\":\"v0.1.8\",\"assets\":[" +
                "{\"name\":\"coophead-manifest.json\",\"digest\":\"sha256:00\",\"browser_download_url\":\"https://dl.test/m\"}," +
                "{\"name\":\"CoopHeadInstaller.exe\",\"digest\":\"sha256:" + sha.ToUpperInvariant() + "\",\"browser_download_url\":\"https://dl.test/exe\"}]}");
            handler.Routes["https://dl.test/exe"] = exe;
            var updater = new PluginUpdater(new HttpClient(handler), Base, Api);

            PluginUpdater.InstallerAsset? asset = await updater.FetchLatestInstallerAsync();

            Assert.NotNull(asset);
            Assert.Equal("v0.1.8", asset!.Tag);
            Assert.Equal(sha, asset.Sha256);
            Assert.Equal(exe, await updater.DownloadInstallerAsync(asset));
        }

        [Fact]
        public async Task LatestInstaller_RejectsTamperedDownload()
        {
            var handler = new FakeHandler();
            handler.Routes[Api + "/latest"] = Encoding.UTF8.GetBytes(
                "{\"tag_name\":\"v0.1.8\",\"assets\":[{\"name\":\"CoopHeadInstaller.exe\",\"digest\":\"sha256:" + new string('a', 64)
                + "\",\"browser_download_url\":\"https://dl.test/exe\"}]}");
            handler.Routes["https://dl.test/exe"] = Encoding.UTF8.GetBytes("something else");
            var updater = new PluginUpdater(new HttpClient(handler), Base, Api);

            PluginUpdater.InstallerAsset? asset = await updater.FetchLatestInstallerAsync();
            await Assert.ThrowsAsync<InvalidDataException>(() => updater.DownloadInstallerAsync(asset!));
        }

        [Fact]
        public async Task LatestInstaller_IsNullWithoutDigest()
        {
            var handler = new FakeHandler();
            handler.Routes[Api + "/latest"] = Encoding.UTF8.GetBytes(
                "{\"tag_name\":\"v0.1.8\",\"assets\":[{\"name\":\"CoopHeadInstaller.exe\",\"browser_download_url\":\"https://dl.test/exe\"}]}");
            var updater = new PluginUpdater(new HttpClient(handler), Base, Api);

            Assert.Null(await updater.FetchLatestInstallerAsync());
        }

        [Fact]
        public async Task ListPublishedVersions_OnlyShowsInstallableStableReleasesInVersionOrder()
        {
            var handler = new FakeHandler();
            handler.Routes[Api + "?per_page=100&page=1"] = Encoding.UTF8.GetBytes("""
                [
                  {"tag_name":"v0.1.5","draft":false,"prerelease":false,"assets":[{"name":"coophead-manifest.json"},{"name":"CoopHead.Plugin.dll"},{"name":"CoopHead.Core.dll"}]},
                  {"tag_name":"v0.1.10","draft":false,"prerelease":false,"assets":[{"name":"coophead-manifest.json"},{"name":"CoopHead.Plugin.dll"},{"name":"CoopHead.Core.dll"}]},
                  {"tag_name":"v0.1.6","draft":true,"prerelease":false,"assets":[{"name":"coophead-manifest.json"}]},
                  {"tag_name":"v0.2.0","draft":false,"prerelease":true,"assets":[{"name":"coophead-manifest.json"}]},
                  {"tag_name":"v0.1.7","draft":false,"prerelease":false,"assets":[{"name":"coophead-manifest.json"},{"name":"CoopHead.Plugin.dll"}]},
                  {"tag_name":"v0.1.4","draft":false,"prerelease":false,"assets":[{"name":"CoopHead.app.zip"}]},
                  {"tag_name":"plugin-v0.1.0","draft":false,"prerelease":false,"assets":[{"name":"coophead-manifest.json"}]}
                ]
                """);
            var updater = new PluginUpdater(new HttpClient(handler), Base, Api);

            Assert.Equal(new[] { "v0.1.10", "v0.1.5" }, await updater.ListPublishedVersionTagsAsync());
        }

        [Fact]
        public async Task FetchSpecificVersion_UsesTagAndRejectsMismatchedManifest()
        {
            var (handler, manifest) = BuildRelease("v0.1.4", Encoding.UTF8.GetBytes("p"), Encoding.UTF8.GetBytes("c"));
            string url = Base + "/download/v0.1.4/coophead-manifest.json";
            handler.Routes[url] = Encoding.UTF8.GetBytes(PluginUpdater.SerializeManifest(manifest));
            var updater = new PluginUpdater(new HttpClient(handler), Base, Api);

            Assert.Equal("v0.1.4", (await updater.FetchManifestForTagAsync("v0.1.4")).Tag);
            Assert.Contains(url, handler.Requested);
            manifest.Tag = "v0.1.5";
            handler.Routes[url] = Encoding.UTF8.GetBytes(PluginUpdater.SerializeManifest(manifest));
            await Assert.ThrowsAsync<InvalidDataException>(() => updater.FetchManifestForTagAsync("v0.1.4"));
            await Assert.ThrowsAsync<ArgumentException>(() => updater.FetchManifestForTagAsync("../evil"));
        }

        [Theory]
        [InlineData("..\\evil.dll")]
        [InlineData("../evil.dll")]
        [InlineData("sub/evil.dll")]
        [InlineData("evil.exe")]
        public void ParseManifest_RejectsUnsafeFileNames(string badName)
        {
            var manifest = new UpdateManifest
            {
                Version = "1",
                Tag = "t",
                Files =
                {
                    new UpdateFile { Name = "CoopHead.Plugin.dll", Sha256 = new string('a', 64) },
                    new UpdateFile { Name = "CoopHead.Core.dll", Sha256 = new string('a', 64) },
                    new UpdateFile { Name = badName, Sha256 = new string('a', 64) }
                }
            };
            Assert.Throws<InvalidDataException>(() => PluginUpdater.ParseManifest(PluginUpdater.SerializeManifest(manifest)));
        }

        [Fact]
        public void ParseManifest_AcceptsPowerShellStyleJson()
        {
            string json = @"{
  ""version"": ""0.1.0+20261127.1200.abc1234"",
  ""tag"": ""plugin-v0.1.0-20261127-120000"",
  ""commit"": ""abc1234"",
  ""publishedUtc"": ""2026-11-27T12:00:00.0000000Z"",
  ""files"": [
    { ""name"": ""CoopHead.Plugin.dll"", ""sha256"": """ + new string('b', 64) + @""", ""size"": 10 },
    { ""name"": ""CoopHead.Core.dll"", ""sha256"": """ + new string('c', 64) + @""", ""size"": 20 }
  ]
}";
            UpdateManifest m = PluginUpdater.ParseManifest(json);
            Assert.Equal("plugin-v0.1.0-20261127-120000", m.Tag);
            Assert.Equal(2, m.Files.Count);
        }

        [Fact]
        public void FormatBuildLabel_ShowsOnlyTheReleaseVersion()
        {
            var legacy = new UpdateManifest
            {
                Version = "0.1.0+20261128.0057.994da8e",
                PublishedUtc = new DateTime(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc)
            };
            Assert.Equal("0.1.0", PluginUpdater.FormatBuildLabel(legacy));

            var release = new UpdateManifest { Version = "0.1.1", PublishedUtc = DateTime.UtcNow };
            Assert.Equal("0.1.1", PluginUpdater.FormatBuildLabel(release));

            Assert.Equal("0.2.0", PluginUpdater.FormatBuildLabel(new UpdateManifest { Version = "0.2.0" }));
            Assert.Equal("1.0.0", PluginUpdater.TrimBuildMetadata("1.0.0"));
        }

        [Fact]
        public async Task InstallFromRelease_RecordsManifestDetectsUpToDateAndRemovesStaleFiles()
        {
            string gameDir = Path.Combine(Path.GetTempPath(), "CoopHeadUpdaterTest_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(gameDir, "Cuphead_Data", "Managed"));
                File.WriteAllBytes(Path.Combine(gameDir, "Cuphead.exe"), new byte[] { 1 });
                File.WriteAllBytes(Path.Combine(gameDir, "Cuphead_Data", "Managed", "Assembly-CSharp.dll"), new byte[] { 2 });
                // Pretend BepInEx is already present so no zip is required.
                Directory.CreateDirectory(Path.Combine(gameDir, "BepInEx", "core"));
                File.WriteAllBytes(Path.Combine(gameDir, "winhttp.dll"), new byte[] { 3 });
                File.WriteAllBytes(Path.Combine(gameDir, "BepInEx", "core", "BepInEx.dll"), new byte[] { 4 });

                // Release 1 ships an extra file.
                byte[] extra = Encoding.UTF8.GetBytes("extra");
                var (handler1, m1) = BuildRelease("r1", Encoding.UTF8.GetBytes("p1"), Encoding.UTF8.GetBytes("c1"));
                m1.Files.Add(new UpdateFile { Name = "CoopHead.Extra.dll", Sha256 = PluginUpdater.ComputeSha256(extra), Size = extra.Length });
                handler1.Routes[$"{Base}/download/r1/CoopHead.Extra.dll"] = extra;
                var files1 = await new PluginUpdater(new HttpClient(handler1), Base).DownloadFilesAsync(m1);
                ModInstaller.Install(gameDir, Array.Empty<byte>(), files1, m1, forceReinstallBepInEx: false, driver: PlatformDrivers.Windows);

                InstallStatus s1 = ModInstaller.Inspect(gameDir, PlatformDrivers.Windows);
                Assert.True(s1.IsCoopHeadInstalled);
                Assert.Equal(m1.Version, s1.InstalledPluginVersion);
                Assert.True(PluginUpdater.IsInstalledUpToDate(gameDir, m1));

                // Release 2 changes the plugin and drops the extra file.
                var (handler2, m2) = BuildRelease("r2", Encoding.UTF8.GetBytes("p2"), Encoding.UTF8.GetBytes("c1"));
                Assert.False(PluginUpdater.IsInstalledUpToDate(gameDir, m2));
                var files2 = await new PluginUpdater(new HttpClient(handler2), Base).DownloadFilesAsync(m2);
                ModInstaller.Install(gameDir, Array.Empty<byte>(), files2, m2, forceReinstallBepInEx: false, driver: PlatformDrivers.Windows);

                string pluginDir = ModInstaller.GetPluginDirectory(gameDir);
                Assert.True(PluginUpdater.IsInstalledUpToDate(gameDir, m2));
                Assert.Equal("p2", File.ReadAllText(Path.Combine(pluginDir, "CoopHead.Plugin.dll")));
                Assert.False(File.Exists(Path.Combine(pluginDir, "CoopHead.Extra.dll")));
                Assert.Empty(Directory.GetFiles(pluginDir, "*.tmp"));
                Assert.Equal("r2", ModInstaller.ReadInstalledManifest(gameDir)!.Tag);
            }
            finally
            {
                if (Directory.Exists(gameDir))
                {
                    Directory.Delete(gameDir, recursive: true);
                }
            }
        }

        [Fact]
        public void BepInExConstants_AreWellFormed()
        {
            Assert.Equal("5.4.23.6", PluginUpdater.BepInExVersion);
            Assert.Equal("BepInEx_win_x64_5.4.23.6.zip", PluginUpdater.BepInExWinX64ArchiveName);
            Assert.Equal(
                "https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.6/BepInEx_win_x64_5.4.23.6.zip",
                PluginUpdater.BepInExWinX64Url);
            Assert.Equal(64, PluginUpdater.BepInExWinX64Sha256.Length);
            Assert.Equal(642076, PluginUpdater.BepInExWinX64Size);
            Assert.EndsWith(
                Path.Combine("CoopHead", "cache"),
                PluginUpdater.GetDefaultBepInExCacheDirectory(),
                StringComparison.Ordinal);
        }

        [Fact]
        public async Task DownloadAndVerifyBepInExAsync_DownloadsVerifiesSha256AndWritesCacheFile()
        {
            string cacheDir = Path.Combine(Path.GetTempPath(), "CoopHeadBepCacheTest_" + Guid.NewGuid().ToString("N"));
            try
            {
                byte[] validZip = Encoding.UTF8.GetBytes("PK-fake-bepinex-win-x64-archive");
                string expectedSha = PluginUpdater.ComputeSha256(validZip);
                var handler = new FakeHandler();
                handler.Routes[PluginUpdater.BepInExWinX64Url] = validZip;
                var updater = new PluginUpdater(new HttpClient(handler), Base);

                byte[] result = await updater.DownloadAndVerifyBepInExAsync(
                    cacheDir,
                    PluginUpdater.BepInExWinX64Url,
                    expectedSha,
                    validZip.Length);

                Assert.Equal(validZip, result);
                Assert.Single(handler.Requested);
                Assert.Equal(PluginUpdater.BepInExWinX64Url, handler.Requested[0]);

                string cachedPath = Path.Combine(cacheDir, PluginUpdater.BepInExWinX64ArchiveName);
                Assert.True(File.Exists(cachedPath));
                Assert.Equal(validZip, File.ReadAllBytes(cachedPath));
                Assert.Empty(Directory.GetFiles(cacheDir, "*.tmp"));
            }
            finally
            {
                if (Directory.Exists(cacheDir))
                {
                    Directory.Delete(cacheDir, recursive: true);
                }
            }
        }

        [Fact]
        public async Task DownloadAndVerifyBepInExAsync_RejectsTamperedResponseAndDoesNotCacheIt()
        {
            string cacheDir = Path.Combine(Path.GetTempPath(), "CoopHeadBepCacheTest_" + Guid.NewGuid().ToString("N"));
            try
            {
                byte[] tamperedZip = new byte[PluginUpdater.BepInExWinX64Size];
                tamperedZip[0] = (byte)'X';
                var handler = new FakeHandler();
                handler.Routes[PluginUpdater.BepInExWinX64Url] = tamperedZip;
                var updater = new PluginUpdater(new HttpClient(handler), Base);

                await Assert.ThrowsAsync<InvalidDataException>(() => updater.DownloadAndVerifyBepInExAsync(cacheDir));

                string cachedPath = Path.Combine(cacheDir, PluginUpdater.BepInExWinX64ArchiveName);
                Assert.False(File.Exists(cachedPath));
                if (Directory.Exists(cacheDir))
                {
                    Assert.Empty(Directory.GetFiles(cacheDir, "*.tmp"));
                }
            }
            finally
            {
                if (Directory.Exists(cacheDir))
                {
                    Directory.Delete(cacheDir, recursive: true);
                }
            }
        }

        [Fact]
        public async Task DownloadAndVerifyBepInExAsync_ReusesValidCacheOfflineAndReplacesCorruptCache()
        {
            string cacheDir = Path.Combine(Path.GetTempPath(), "CoopHeadBepCacheTest_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(cacheDir);
                byte[] validZip = Encoding.UTF8.GetBytes("PK-valid-cached-bepinex-zip");
                string expectedSha = PluginUpdater.ComputeSha256(validZip);
                string cachedPath = Path.Combine(cacheDir, PluginUpdater.BepInExWinX64ArchiveName);
                File.WriteAllBytes(cachedPath, validZip);

                // Offline handler (no routes): valid cache must be returned with zero HTTP calls.
                var offlineHandler = new FakeHandler();
                var offlineUpdater = new PluginUpdater(new HttpClient(offlineHandler), Base);
                byte[] fromCache = await offlineUpdater.DownloadAndVerifyBepInExAsync(
                    cacheDir,
                    PluginUpdater.BepInExWinX64Url,
                    expectedSha,
                    validZip.Length);
                Assert.Equal(validZip, fromCache);
                Assert.Empty(offlineHandler.Requested);

                // Corrupt cache of the exact expected length must be ignored and overwritten on download.
                byte[] corruptZip = (byte[])validZip.Clone();
                corruptZip[^1] ^= 0xFF;
                File.WriteAllBytes(cachedPath, corruptZip);

                var onlineHandler = new FakeHandler();
                onlineHandler.Routes[PluginUpdater.BepInExWinX64Url] = validZip;
                var onlineUpdater = new PluginUpdater(new HttpClient(onlineHandler), Base);
                byte[] repaired = await onlineUpdater.DownloadAndVerifyBepInExAsync(
                    cacheDir,
                    PluginUpdater.BepInExWinX64Url,
                    expectedSha,
                    validZip.Length);
                Assert.Equal(validZip, repaired);
                Assert.Single(onlineHandler.Requested);
                Assert.Equal(validZip, File.ReadAllBytes(cachedPath));
                Assert.Empty(Directory.GetFiles(cacheDir, "*.tmp"));
            }
            finally
            {
                if (Directory.Exists(cacheDir))
                {
                    Directory.Delete(cacheDir, recursive: true);
                }
            }
        }

        [Fact]
        public async Task LatestInstaller_FindsPlatformSpecificAssetByFileName()
        {
            byte[] appImage = Encoding.UTF8.GetBytes("appimage-bytes");
            string sha = PluginUpdater.ComputeSha256(appImage);
            var handler = new FakeHandler();
            handler.Routes[Api + "/latest"] = Encoding.UTF8.GetBytes(
                "{\"tag_name\":\"v0.2.7\",\"assets\":[" +
                "{\"name\":\"CoopHeadInstaller.exe\",\"digest\":\"sha256:" + new string('1', 64) + "\",\"browser_download_url\":\"https://dl.test/win\"}," +
                "{\"name\":\"CoopHead-linux-x64.AppImage\",\"digest\":\"sha256:" + sha + "\",\"browser_download_url\":\"https://dl.test/linux\"}]}");
            handler.Routes["https://dl.test/linux"] = appImage;
            var updater = new PluginUpdater(new HttpClient(handler), Base, Api);

            PluginUpdater.InstallerAsset? linuxAsset = await updater.FetchLatestInstallerAsync(PluginUpdater.LinuxAppImageFileName);
            Assert.NotNull(linuxAsset);
            Assert.Equal("https://dl.test/linux", linuxAsset!.DownloadUrl);
            Assert.Equal(appImage, await updater.DownloadInstallerAsync(linuxAsset));
        }

        [Fact]
        public async Task DownloadAndVerifyBepInExAsync_CachesMacOsSpecSeparately()
        {
            string cacheDir = Path.Combine(Path.GetTempPath(), "CoopHeadBepMacCacheTest_" + Guid.NewGuid().ToString("N"));
            try
            {
                byte[] macZip = Encoding.UTF8.GetBytes("PK-mac-universal");
                var spec = new BepInExPackageSpec
                {
                    Version = PluginUpdater.BepInExVersion,
                    ArchiveName = PluginUpdater.BepInExMacOsUniversalArchiveName,
                    DownloadUrl = PluginUpdater.BepInExMacOsUniversalUrl,
                    ExpectedSha256 = PluginUpdater.ComputeSha256(macZip),
                    ExpectedSize = 0
                };
                var handler = new FakeHandler();
                handler.Routes[PluginUpdater.BepInExMacOsUniversalUrl] = macZip;
                var updater = new PluginUpdater(new HttpClient(handler), Base);

                byte[] result = await updater.DownloadAndVerifyBepInExAsync(spec, cacheDir);
                Assert.Equal(macZip, result);
                Assert.True(File.Exists(Path.Combine(cacheDir, PluginUpdater.BepInExMacOsUniversalArchiveName)));
            }
            finally
            {
                if (Directory.Exists(cacheDir))
                {
                    Directory.Delete(cacheDir, recursive: true);
                }
            }
        }

        [Fact]
        public async Task LatestInstaller_RecognizesDedicatedLauncherOnlyTagForStableAndBeta()
        {
            byte[] exe = Encoding.UTF8.GetBytes("launcher-only-v0.2.8");
            string sha = PluginUpdater.ComputeSha256(exe);
            var handler = new FakeHandler();
            handler.Routes[Api + "?per_page=30"] = Encoding.UTF8.GetBytes(
                "[" +
                "{\"tag_name\":\"launcher-v0.2.9\",\"draft\":false,\"prerelease\":true,\"assets\":[{\"name\":\"CoopHeadInstaller.exe\",\"digest\":\"sha256:" + new string('9', 64) + "\",\"browser_download_url\":\"https://dl.test/beta-launcher\"}]}," +
                "{\"tag_name\":\"launcher-v0.2.8\",\"draft\":false,\"prerelease\":false,\"assets\":[{\"name\":\"CoopHeadInstaller.exe\",\"digest\":\"sha256:" + sha + "\",\"browser_download_url\":\"https://dl.test/stable-launcher\"}]}," +
                "{\"tag_name\":\"v0.2.7\",\"draft\":false,\"prerelease\":false,\"assets\":[{\"name\":\"CoopHeadInstaller.exe\",\"digest\":\"sha256:" + new string('7', 64) + "\",\"browser_download_url\":\"https://dl.test/full\"}]}" +
                "]");
            var updater = new PluginUpdater(new HttpClient(handler), Base, Api);

            PluginUpdater.InstallerAsset? stable = await updater.FetchLatestInstallerAsync(PluginUpdater.InstallerFileName, includePrereleases: false);
            Assert.NotNull(stable);
            Assert.Equal("launcher-v0.2.8", stable!.Tag);

            PluginUpdater.InstallerAsset? beta = await updater.FetchLatestInstallerAsync(PluginUpdater.InstallerFileName, includePrereleases: true);
            Assert.NotNull(beta);
            Assert.Equal("launcher-v0.2.9", beta!.Tag);
        }

        [Fact]
        public void ModVersion_FindNewestPublishedPluginVersion_IgnoresLauncherOnlyAndIncompleteReleases()
        {
            string json = """
                [
                  {"tag_name":"launcher-v0.2.9","draft":false,"prerelease":true,"assets":[{"name":"CoopHeadInstaller.exe"}]},
                  {"tag_name":"v0.2.8","draft":false,"prerelease":true,"assets":[{"name":"CoopHeadInstaller.exe"}]},
                  {"tag_name":"v0.2.7","draft":true,"prerelease":true,"assets":[{"name":"coophead-manifest.json"},{"name":"CoopHead.Plugin.dll"},{"name":"CoopHead.Core.dll"}]},
                  {"tag_name":"v0.2.6","draft":false,"prerelease":true,"assets":[{"name":"coophead-manifest.json"},{"name":"CoopHead.Plugin.dll"},{"name":"CoopHead.Core.dll"}]}
                ]
                """;
            Assert.Equal("0.2.6", CoopHead.Core.Net.ModVersion.FindNewestPublishedPluginVersion(json));
        }

        [Fact]
        public async Task AlphaChannel_ListsAndFetchesAlphaTagsWithoutHiJackingLatest()
        {
            var handler = new FakeHandler();
            handler.Routes[Api + "?per_page=100&page=1"] = Encoding.UTF8.GetBytes("""
                [
                  {"tag_name":"alpha-thin-guest","draft":false,"prerelease":true,"published_at":"2026-12-05T14:00:00Z","assets":[{"name":"coophead-manifest.json"},{"name":"CoopHead.Plugin.dll"},{"name":"CoopHead.Core.dll"}]},
                  {"tag_name":"alpha-ui-overhaul","draft":false,"prerelease":true,"published_at":"2026-12-05T13:00:00Z","assets":[{"name":"coophead-manifest.json"},{"name":"CoopHead.Plugin.dll"},{"name":"CoopHead.Core.dll"}]},
                  {"tag_name":"alpha-draft","draft":true,"prerelease":true,"published_at":"2026-12-05T15:00:00Z","assets":[{"name":"coophead-manifest.json"},{"name":"CoopHead.Plugin.dll"},{"name":"CoopHead.Core.dll"}]},
                  {"tag_name":"v0.2.6","draft":false,"prerelease":true,"published_at":"2026-12-01T10:00:00Z","assets":[{"name":"coophead-manifest.json"},{"name":"CoopHead.Plugin.dll"},{"name":"CoopHead.Core.dll"}]},
                  {"tag_name":"v0.1.9","draft":false,"prerelease":false,"published_at":"2026-11-29T10:00:00Z","assets":[{"name":"coophead-manifest.json"},{"name":"CoopHead.Plugin.dll"},{"name":"CoopHead.Core.dll"}]}
                ]
                """);
            (_, UpdateManifest betaManifest) = BuildRelease("v0.2.6", new byte[] { 1 }, new byte[] { 2 });
            handler.Routes[Base + "/download/v0.2.6/" + PluginUpdater.ManifestFileName] =
                Encoding.UTF8.GetBytes(PluginUpdater.SerializeManifest(betaManifest));
            (_, UpdateManifest alphaManifest) = BuildRelease("alpha-thin-guest", new byte[] { 3 }, new byte[] { 4 });
            alphaManifest.Version = "0.2.0-alpha.thin-guest.1234567";
            handler.Routes[Base + "/download/alpha-thin-guest/" + PluginUpdater.ManifestFileName] =
                Encoding.UTF8.GetBytes(PluginUpdater.SerializeManifest(alphaManifest));

            var updater = new PluginUpdater(new HttpClient(handler), Base, Api);

            Assert.True(PluginUpdater.IsAlphaTag("alpha-thin-guest"));
            Assert.False(PluginUpdater.IsAlphaTag("v0.2.6"));
            Assert.False(PluginUpdater.IsAlphaTag("alpha-InvalidUpper"));

            Assert.Equal(new[] { "v0.1.9" }, await updater.ListPublishedVersionTagsAsync(includePrereleases: false, includeAlpha: false));
            Assert.Equal(new[] { "v0.1.9", "alpha-thin-guest", "alpha-ui-overhaul" }, await updater.ListPublishedVersionTagsAsync(includePrereleases: false, includeAlpha: true));
            Assert.Equal(new[] { "v0.2.6", "v0.1.9", "alpha-thin-guest", "alpha-ui-overhaul" }, await updater.ListPublishedVersionTagsAsync(includePrereleases: true, includeAlpha: true));

            UpdateManifest latestBeta = await updater.FetchLatestManifestAsync(includePrereleases: true);
            Assert.Equal("v0.2.6", latestBeta.Tag);

            UpdateManifest pinnedAlpha = await updater.FetchManifestForTagAsync("alpha-thin-guest");
            Assert.Equal("alpha-thin-guest", pinnedAlpha.Tag);
            Assert.Equal("alpha-thin-guest", PluginUpdater.FormatPrefixedLabel(pinnedAlpha));
        }
    }
}
