using System.Net;
using System.Text;
using CoopHead.Core.Installer;
using Xunit;

namespace CoopHead.Tests
{
    public class PluginUpdaterTests
    {
        private const string Base = "https://example.test/owner/repo/releases";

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
                ModInstaller.Install(gameDir, Array.Empty<byte>(), files1, m1, forceReinstallBepInEx: false);

                InstallStatus s1 = ModInstaller.Inspect(gameDir);
                Assert.True(s1.IsCoopHeadInstalled);
                Assert.Equal(m1.Version, s1.InstalledPluginVersion);
                Assert.True(PluginUpdater.IsInstalledUpToDate(gameDir, m1));

                // Release 2 changes the plugin and drops the extra file.
                var (handler2, m2) = BuildRelease("r2", Encoding.UTF8.GetBytes("p2"), Encoding.UTF8.GetBytes("c1"));
                Assert.False(PluginUpdater.IsInstalledUpToDate(gameDir, m2));
                var files2 = await new PluginUpdater(new HttpClient(handler2), Base).DownloadFilesAsync(m2);
                ModInstaller.Install(gameDir, Array.Empty<byte>(), files2, m2, forceReinstallBepInEx: false);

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
    }
}
