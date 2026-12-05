using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using CoopHead.Core.Net;
using CoopHead.Plugin.Session;
using UnityEngine;
using UnityEngine.Networking;

namespace CoopHead.Plugin.UI
{
    /// <summary>
    /// Keeps players on the same CoopHead release even when the game is started without the launcher
    /// (Steam "Join game" invites start Cuphead directly). Two cases show a native vintage card:
    ///   1. At startup a newer release exists on GitHub  → Update now / Not now / Skip this version.
    ///   2. The partner runs a different release (handshake rejected) → who has to update, and Update now.
    /// "Update now" quits the game and runs the launcher with --update-and-launch (it records its path in
    /// %LOCALAPPDATA%\CoopHead\launcher-path.txt), which updates, then restarts Cuphead and rejoins the lobby.
    /// </summary>
    public sealed class UpdatePrompt : MonoBehaviour
    {
        private const string ManifestUrl = "https://github.com/dchequer/CoopHead/releases/latest/download/coophead-manifest.json";
        private const string ReleasesUrl = "https://github.com/dchequer/CoopHead/releases/latest";
        private const string ReleasesApiUrl = "https://api.github.com/repos/dchequer/CoopHead/releases";

        private enum Kind
        {
            None,
            NewRelease,
            PartnerNewer,
            PartnerOlder
        }

        private static UpdatePrompt _instance;

        private Kind _kind = Kind.None;
        private string _otherVersion = string.Empty;
        private string _partnerName = string.Empty;
        private string _lobbyToRejoin = string.Empty;
        private NativeCoopModal _modal;

        /// <summary>True while the update card is shown.</summary>
        public static bool IsOpen => _instance != null && _instance._kind != Kind.None;

        private static string DataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CoopHead");
        private static string LauncherPathFile => Path.Combine(DataDir, "launcher-path.txt");
        private static string SkipVersionFile => Path.Combine(DataDir, "skip-version.txt");

        private void Awake()
        {
            _instance = this;
            _modal = gameObject.AddComponent<NativeCoopModal>();
            _modal.Initialize(1300);
        }

        private void Start()
        {
            if (CoopSessionManager.Instance != null)
            {
                CoopSessionManager.Instance.OnModVersionMismatch += OnModVersionMismatch;
            }

            if (ModVersion.IsDevBuild(CoopSessionManager.LocalModVersion))
            {
                CoopSessionManager.Instance?.Log?.LogInfo("Dev build of CoopHead: skipping the update check.");
                return;
            }
            if (ModVersion.IsAlphaBuild(CoopSessionManager.LocalModVersion))
            {
                CoopSessionManager.Instance?.Log?.LogInfo("Alpha branch build of CoopHead (" + CoopSessionManager.LocalModVersion + "): skipping startup update check.");
                return;
            }
            StartCoroutine(CheckLatestRelease());
        }

        private IEnumerator CheckLatestRelease()
        {
            if (CoopHead.Core.Installer.ReleaseChannel.IncludeBeta())
            {
                yield return CheckLatestBetaRelease();
                yield break;
            }

            using (UnityWebRequest req = UnityWebRequest.Get(ManifestUrl))
            {
                req.timeout = 10;
                yield return req.SendWebRequest();
                if (req.isNetworkError || req.isHttpError)
                {
                    CoopSessionManager.Instance?.Log?.LogWarning("Update check failed: " + req.error);
                    yield break;
                }

                Match m = Regex.Match(req.downloadHandler.text ?? string.Empty, "\"version\"\\s*:\\s*\"([^\"]+)\"");
                if (!m.Success)
                {
                    yield break;
                }
                string latest = ModVersion.Normalize(m.Groups[1].Value);
                string local = CoopSessionManager.LocalModVersion;
                CoopSessionManager.Instance?.Log?.LogInfo("CoopHead " + local + " installed, latest release " + latest + ".");
                if (ModVersion.Compare(latest, local) > 0 && ReadSkippedVersion() != latest && _kind == Kind.None)
                {
                    OpenModal(Kind.NewRelease, latest, string.Empty, string.Empty);
                }
            }
        }

        /// <summary>
        /// Beta channel (launcher "Include beta releases"): GitHub's "latest" skips pre-releases, so read the
        /// release list instead. The public API only lists published releases (no drafts); take the highest tag.
        /// </summary>
        private IEnumerator CheckLatestBetaRelease()
        {
            using (UnityWebRequest req = UnityWebRequest.Get(ReleasesApiUrl + "?per_page=30"))
            {
                req.timeout = 10;
                req.SetRequestHeader("User-Agent", "CoopHead");
                req.SetRequestHeader("Accept", "application/vnd.github+json");
                yield return req.SendWebRequest();
                if (req.isNetworkError || req.isHttpError)
                {
                    CoopSessionManager.Instance?.Log?.LogWarning("Beta update check failed: " + req.error);
                    yield break;
                }

                string latest = string.Empty;
                foreach (Match m in Regex.Matches(req.downloadHandler.text ?? string.Empty, "\"tag_name\"\\s*:\\s*\"v(\\d+\\.\\d+\\.\\d+)\""))
                {
                    string v = m.Groups[1].Value;
                    if (latest.Length == 0 || ModVersion.Compare(v, latest) > 0)
                    {
                        latest = v;
                    }
                }
                if (latest.Length == 0)
                {
                    yield break;
                }

                string local = CoopSessionManager.LocalModVersion;
                CoopSessionManager.Instance?.Log?.LogInfo("CoopHead " + local + " installed, latest release (beta channel) " + latest + ".");
                if (ModVersion.Compare(latest, local) > 0 && ReadSkippedVersion() != latest && _kind == Kind.None)
                {
                    OpenModal(Kind.NewRelease, latest, string.Empty, string.Empty);
                }
            }
        }

        private void OnModVersionMismatch(string partnerName, string partnerVersion, string lobby)
        {
            Kind kind = ModVersion.Compare(partnerVersion, CoopSessionManager.LocalModVersion) > 0
                ? Kind.PartnerNewer
                : Kind.PartnerOlder;
            OpenModal(kind, partnerVersion ?? string.Empty, string.IsNullOrEmpty(partnerName) ? "Your friend" : partnerName, lobby ?? string.Empty);
        }

        private void OpenModal(Kind kind, string otherVersion, string partnerName, string lobby)
        {
            _kind = kind;
            _otherVersion = otherVersion;
            _partnerName = partnerName;
            _lobbyToRejoin = lobby;

            _modal.Open(
                "COOPHEAD UPDATE",
                BuildMessage,
                BuildRows,
                () => "ENTER / A: SELECT     ESC / B: DISMISS",
                onClose: () => _kind = Kind.None,
                width: 580f);
        }

        private string BuildMessage()
        {
            string local = CoopSessionManager.LocalModVersion;
            switch (_kind)
            {
                case Kind.NewRelease:
                    return "CoopHead <b>" + _otherVersion + "</b> is available (you have " + local + ").\n"
                        + "Online co-op requires both players to run the same release.";
                case Kind.PartnerNewer:
                    return _partnerName + " has CoopHead <b>" + _otherVersion + "</b> (you have " + local + ").\n"
                        + "Update now to play together.";
                case Kind.PartnerOlder:
                    return _partnerName + " has an older CoopHead (" + _otherVersion + ", you have <b>" + local + "</b>).\n"
                        + "Ask them to update from the CoopHead launcher, then invite again.";
                default:
                    return string.Empty;
            }
        }

        private List<NativeCoopModal.RowSpec> BuildRows()
        {
            var rows = new List<NativeCoopModal.RowSpec>();
            if (_kind != Kind.PartnerOlder)
            {
                rows.Add(new NativeCoopModal.RowSpec
                {
                    Label = HasLauncher() ? "UPDATE NOW" : "DOWNLOAD UPDATE",
                    OnAccept = UpdateNow
                });
                rows.Add(new NativeCoopModal.RowSpec
                {
                    Label = "NOT NOW",
                    OnAccept = () => _modal.Close(true)
                });
                if (_kind == Kind.NewRelease)
                {
                    rows.Add(new NativeCoopModal.RowSpec
                    {
                        Label = "SKIP THIS VERSION",
                        OnAccept = () =>
                        {
                            WriteSkippedVersion(_otherVersion);
                            _modal.Close(true);
                        }
                    });
                }
            }
            else
            {
                rows.Add(new NativeCoopModal.RowSpec
                {
                    Label = "OK",
                    OnAccept = () => _modal.Close(true)
                });
            }
            return rows;
        }

        private static bool HasLauncher()
        {
            string path = ReadLauncherPath();
            return !string.IsNullOrEmpty(path) && File.Exists(path);
        }

        private static string ReadLauncherPath()
        {
            try
            {
                return File.Exists(LauncherPathFile) ? File.ReadAllText(LauncherPathFile).Trim() : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private void UpdateNow()
        {
            string launcher = ReadLauncherPath();
            if (string.IsNullOrEmpty(launcher) || !File.Exists(launcher))
            {
                Application.OpenURL(ReleasesUrl);
                _modal.Close(true);
                return;
            }

            string args = "--update-and-launch";
            string lobby = !string.IsNullOrEmpty(_lobbyToRejoin) ? _lobbyToRejoin : CoopSessionManager.Instance?.LastJoinedLobbyCode;
            if (!string.IsNullOrEmpty(lobby))
            {
                CoopSessionManager.WritePendingLobby(lobby);
                args += " --connect-lobby " + lobby;
            }
            try
            {
                Process.Start(new ProcessStartInfo(launcher, args) { UseShellExecute = true });
                CoopSessionManager.Instance?.Log?.LogInfo("Starting the launcher to update (" + args + ") and quitting.");
                Application.Quit();
            }
            catch (Exception ex)
            {
                CoopSessionManager.Instance?.Log?.LogWarning("Could not start the launcher for update (" + ex.Message + "); opening browser.");
                Application.OpenURL(ReleasesUrl);
                _modal.Close(true);
            }
        }

        private static string ReadSkippedVersion()
        {
            try
            {
                return File.Exists(SkipVersionFile) ? File.ReadAllText(SkipVersionFile).Trim() : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static void WriteSkippedVersion(string version)
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                File.WriteAllText(SkipVersionFile, version ?? string.Empty);
            }
            catch
            {
            }
        }
    }
}
