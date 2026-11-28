using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Globalization;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using CoopHead.Core.Installer;
using Microsoft.Win32;

namespace CoopHead.Installer
{
    public partial class MainWindow : Window
    {
        private const string GitHubUrl = "https://github.com/dchequer/CoopHead";

        private static readonly HttpClient Http = PluginUpdater.CreateDefaultHttpClient();
        private readonly PluginUpdater _updater = new PluginUpdater(Http);

        private bool _isBusy;
        private string _busyTitle = "WORKING...";
        private bool _isCheckingUpdates;
        private UpdateManifest? _latestRelease;
        private string? _updateCheckError;
        private bool _primaryInstalls;

        public MainWindow()
        {
            InitializeComponent();
            Loaded += async (_, __) =>
            {
                AutoDetectCuphead();
                if (AutoUpdateAndLaunch)
                {
                    await UpdateAndLaunchFromGameAsync(AutoLaunchLobby);
                    return;
                }
                await CheckForUpdatesAsync();
            };
        }

        /// <summary>Set from "--update-and-launch" (the in-game update window).</summary>
        public bool AutoUpdateAndLaunch { get; set; }
        /// <summary>Set from "--connect-lobby ID": the Steam lobby to rejoin after updating.</summary>
        public string? AutoLaunchLobby { get; set; }

        /// <summary>Asks GitHub Releases for the newest published plugin build (no exe rebuild needed).</summary>
        private async Task<UpdateManifest?> CheckForUpdatesAsync()
        {
            _isCheckingUpdates = true;
            RefreshStatus();
            try
            {
                _latestRelease = await _updater.FetchLatestManifestAsync();
                _updateCheckError = null;
            }
            catch (Exception ex)
            {
                _latestRelease = null;
                _updateCheckError = ex.Message;
            }
            finally
            {
                _isCheckingUpdates = false;
                RefreshStatus();
            }
            return _latestRelease;
        }

        private bool IsUpdateAvailable(InstallStatus status)
        {
            if (_latestRelease == null || !status.IsCoopHeadInstalled)
            {
                return false;
            }
            try
            {
                return !PluginUpdater.IsInstalledUpToDate(GamePathBox.Text.Trim(), _latestRelease);
            }
            catch
            {
                return true;
            }
        }

        // ===================== Window chrome: hit-testing, drag, min/close =====================

        // Win32 hit-test codes (WM_NCHITTEST results).
        private const int WM_NCHITTEST = 0x0084;
        internal const int HTTRANSPARENT = -1;
        internal const int HTCLIENT = 1;
        internal const int HTLEFT = 10;
        internal const int HTRIGHT = 11;
        internal const int HTTOP = 12;
        internal const int HTTOPLEFT = 13;
        internal const int HTTOPRIGHT = 14;
        internal const int HTBOTTOM = 15;
        internal const int HTBOTTOMLEFT = 16;
        internal const int HTBOTTOMRIGHT = 17;

        /// <summary>Resize band around the visible card border, in DIPs: this much outside and inside it.</summary>
        private const double GripOutside = 4;
        private const double GripInside = 5;
        /// <summary>How far along each edge from a corner the diagonal (corner) resize applies.</summary>
        private const double CornerGrip = 16;

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            (PresentationSource.FromVisual(this) as HwndSource)?.AddHook(WndProc);
        }

        protected override void OnStateChanged(EventArgs e)
        {
            base.OnStateChanged(e);
            // The launcher is a fixed card layout; Win+Up / Aero snap maximizing it only stretches the shadow.
            if (WindowState == WindowState.Maximized)
            {
                WindowState = WindowState.Normal;
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WM_NCHITTEST)
            {
                return IntPtr.Zero;
            }
            long lp = lParam.ToInt64();
            var screen = new Point(unchecked((short)(lp & 0xFFFF)), unchecked((short)((lp >> 16) & 0xFFFF)));
            handled = true;
            return new IntPtr(HitTestCard(PointFromScreen(screen), WindowState == WindowState.Normal));
        }

        /// <summary>
        /// Maps a point (window DIPs) to a Win32 hit-test code using the visible card bounds, so the resize
        /// cursor appears on the border the user sees, not on the invisible shadow margin.
        /// </summary>
        internal int HitTestCard(Point p, bool allowResize)
        {
            Rect card = Card.TransformToAncestor(this).TransformBounds(new Rect(Card.RenderSize));
            Rect outer = card;
            outer.Inflate(GripOutside, GripOutside);
            if (!outer.Contains(p))
            {
                return HTTRANSPARENT;
            }
            if (!allowResize || ResizeMode != ResizeMode.CanResize)
            {
                return card.Contains(p) ? HTCLIENT : HTTRANSPARENT;
            }

            bool left = p.X < card.Left + GripInside;
            bool right = p.X > card.Right - GripInside;
            bool top = p.Y < card.Top + GripInside;
            bool bottom = p.Y > card.Bottom - GripInside;
            bool nearLeft = p.X < card.Left + CornerGrip;
            bool nearRight = p.X > card.Right - CornerGrip;
            bool nearTop = p.Y < card.Top + CornerGrip;
            bool nearBottom = p.Y > card.Bottom - CornerGrip;

            if ((top && nearLeft) || (left && nearTop)) return HTTOPLEFT;
            if ((top && nearRight) || (right && nearTop)) return HTTOPRIGHT;
            if ((bottom && nearLeft) || (left && nearBottom)) return HTBOTTOMLEFT;
            if ((bottom && nearRight) || (right && nearBottom)) return HTBOTTOMRIGHT;
            if (left) return HTLEFT;
            if (right) return HTRIGHT;
            if (top) return HTTOP;
            if (bottom) return HTBOTTOM;
            return HTCLIENT;
        }

        /// <summary>
        /// Drag the window from any empty spot of the card. Buttons, text boxes and checkboxes mark the
        /// click as handled, so it never reaches here for interactive controls.
        /// </summary>
        private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Pressed)
            {
                DragMove();
            }
        }

        private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        // ===================== Version labels =====================

        private static string InstallerVersion =>
            Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

        private static string Describe(UpdateManifest m) =>
            $"CoopHead {PluginUpdater.FormatBuildLabel(m)}" +
            (string.IsNullOrEmpty(m.Commit) ? string.Empty : $"\nCommit {m.Commit}") +
            (m.PublishedUtc == default ? string.Empty
                : $"\nPublished {m.PublishedUtc.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.InvariantCulture)}");

        private void RefreshVersionBadge(InstallStatus status)
        {
            UpdateManifest? installed = status.IsCoopHeadInstalled ? status.InstalledManifest : null;
            if (installed != null)
            {
                VersionBadgeText.Text = "v" + PluginUpdater.FormatBuildLabel(installed);
                VersionBadge.ToolTip = "Installed plugin\n" + Describe(installed) + "\n\nLauncher v" + InstallerVersion;
            }
            else if (status.IsCoopHeadInstalled)
            {
                VersionBadgeText.Text = "v" + PluginUpdater.TrimBuildMetadata(status.InstalledPluginVersion);
                VersionBadge.ToolTip = "Installed plugin (local build)\nLauncher v" + InstallerVersion;
            }
            else
            {
                VersionBadgeText.Text = "v" + InstallerVersion;
                VersionBadge.ToolTip = "CoopHead launcher v" + InstallerVersion + "\nThe plugin is not installed yet.";
            }
        }

        // ===================== Game folder =====================

        private void AutoDetectCuphead()
        {
            string detected = SteamLibraryLocator.FindCupheadDirectory();
            GamePathBox.Text = WithRealCasing(detected);
            RefreshStatus();
        }

        /// <summary>Steam stores library paths lowercased ("c:\program files (x86)\steam"); show the real folder names.</summary>
        private static string WithRealCasing(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
                {
                    return path;
                }
                var dir = new DirectoryInfo(Path.GetFullPath(path));
                var parts = new List<string>();
                while (dir.Parent != null)
                {
                    DirectoryInfo? real = Array.Find(dir.Parent.GetDirectories(dir.Name), d => true);
                    parts.Insert(0, real?.Name ?? dir.Name);
                    dir = dir.Parent;
                }
                return Path.Combine(dir.Name.ToUpperInvariant(), Path.Combine(parts.ToArray()));
            }
            catch
            {
                return path;
            }
        }

        private void GamePathBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            RefreshStatus();
        }

        private void Browse_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "Select Cuphead.exe inside your Cuphead folder",
                Filter = "Cuphead Executable (Cuphead.exe)|Cuphead.exe",
                FileName = "Cuphead.exe",
                CheckFileExists = true
            };

            if (Directory.Exists(GamePathBox.Text))
            {
                dialog.InitialDirectory = GamePathBox.Text;
            }

            if (dialog.ShowDialog(this) == true)
            {
                string? dir = Path.GetDirectoryName(dialog.FileName);
                if (!string.IsNullOrEmpty(dir))
                {
                    GamePathBox.Text = dir;
                    RefreshStatus();
                }
            }
        }

        // ===================== Status banner =====================

        private enum BannerKind { Good, Warn, Bad, Busy }

        private static class Icons
        {
            public const string Check = "M 13,24 L 20,31 L 33,17";
            public const string Download = "M 23,12 L 23,29 M 16,23 L 23,30 L 30,23 M 14,35 L 32,35";
            public const string Alert = "M 23,12 L 23,27 M 23,34 L 23,34.2";
            public const string Cross = "M 16,16 L 30,30 M 30,16 L 16,30";
            public const string Dots = "M 13,23 L 13.2,23 M 23,23 L 23.2,23 M 33,23 L 33.2,23";
        }

        private void SetBanner(BannerKind kind, string icon, string title, string subtitle, string? tooltip = null)
        {
            (string c0, string c1, string border, string ring, string circle) = kind switch
            {
                BannerKind.Good => ("#234431", "#1B3024", "#3E7A55", "#1F3A2A", "#3BA864"),
                BannerKind.Warn => ("#45351A", "#2C2213", "#8A6A22", "#3A2C14", "#D9A428"),
                BannerKind.Bad => ("#4A2220", "#2D1715", "#8A3A33", "#3A1A18", "#D9534A"),
                _ => ("#2F2721", "#241E18", "#4A3E33", "#2A221B", "#6E5F4C"),
            };
            StatusBannerStop0.Color = (Color)ColorConverter.ConvertFromString(c0);
            StatusBannerStop1.Color = (Color)ColorConverter.ConvertFromString(c1);
            StatusBanner.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(border));
            StatusIconRing.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(ring));
            StatusIconCircle.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(circle));
            StatusIconPath.Data = Geometry.Parse(icon);
            StatusIconPath.StrokeThickness = icon == Icons.Dots ? 5.5 : 4.2;
            StatusTitle.Text = title;
            StatusSubtitle.Text = subtitle;
            StatusBanner.ToolTip = tooltip;
        }

        private void SetComponent(System.Windows.Shapes.Path icon, System.Windows.Controls.TextBlock text, string message, string brushKey, string iconData)
        {
            var brush = (Brush)FindResource(brushKey);
            text.Text = message;
            text.Foreground = brush;
            icon.Stroke = brush;
            icon.Data = Geometry.Parse(iconData);
        }

        private const string SmallCheck = "M 2,9 L 7,14 L 16,4";
        private const string SmallDot = "M 7,9 L 11,9";
        private const string SmallArrow = "M 9,2 L 9,14 M 4,9 L 9,14 L 14,9";
        private const string SmallCross = "M 4,4 L 14,14 M 14,4 L 4,14";

        private void RefreshStatus()
        {
            if (!IsLoaded)
            {
                return;
            }

            string dir = GamePathBox.Text.Trim();
            InstallStatus status = ModInstaller.Inspect(dir);
            bool updateAvailable = status.IsValidGameDirectory && IsUpdateAvailable(status);
            string? latestLabel = _latestRelease != null ? "v" + PluginUpdater.FormatBuildLabel(_latestRelease) : null;
            string? releaseTip = _latestRelease != null ? "Latest release\n" + Describe(_latestRelease) : _updateCheckError;

            RefreshVersionBadge(status);

            // ---- Folder problem line ----
            if (!status.IsValidGameDirectory)
            {
                PathValidationText.Text = string.IsNullOrEmpty(dir)
                    ? "Cuphead wasn't found automatically. Click Change and select Cuphead.exe."
                    : "Cuphead.exe / Assembly-CSharp.dll not found in this folder.";
                PathValidationText.Foreground = (Brush)FindResource("StatusBad");
                PathValidationText.Visibility = Visibility.Visible;
            }
            else if (status.IsGameRunning)
            {
                PathValidationText.Text = "Cuphead is running. Close the game to install, repair or uninstall.";
                PathValidationText.Foreground = (Brush)FindResource("StatusWarn");
                PathValidationText.Visibility = Visibility.Visible;
            }
            else
            {
                PathValidationText.Visibility = Visibility.Collapsed;
            }

            // ---- Component cards ----
            if (!status.IsValidGameDirectory)
            {
                SetComponent(BepIcon, BepStatusText, "—", "TextFaint", SmallDot);
                SetComponent(ModIcon, ModStatusText, "—", "TextFaint", SmallDot);
                ModStatusText.ToolTip = null;
            }
            else
            {
                if (status.IsBepInExInstalled)
                    SetComponent(BepIcon, BepStatusText, "Installed", "StatusGood", SmallCheck);
                else
                    SetComponent(BepIcon, BepStatusText, "Will be installed", "StatusWarn", SmallArrow);

                string installed = "v" + (status.InstalledManifest != null
                    ? PluginUpdater.FormatBuildLabel(status.InstalledManifest)
                    : PluginUpdater.TrimBuildMetadata(status.InstalledPluginVersion));
                if (!status.IsCoopHeadInstalled)
                    SetComponent(ModIcon, ModStatusText, latestLabel != null ? $"Not installed · {latestLabel} available" : "Not installed", "StatusWarn", SmallArrow);
                else if (updateAvailable)
                    SetComponent(ModIcon, ModStatusText, $"{installed} · update to {latestLabel}", "StatusWarn", SmallArrow);
                else if (_latestRelease != null)
                    SetComponent(ModIcon, ModStatusText, $"{installed} · latest", "StatusGood", SmallCheck);
                else
                    SetComponent(ModIcon, ModStatusText, installed, "StatusGood", SmallCheck);
                ModStatusText.ToolTip = status.InstalledManifest != null ? "Installed plugin\n" + Describe(status.InstalledManifest) : null;
            }

            // ---- Banner + primary action ----
            _primaryInstalls = status.IsValidGameDirectory && !status.IsCoopHeadInstalled;
            if (_isBusy)
            {
                // Title/subtitle are driven by SetProgress while an operation runs.
            }
            else if (!status.IsValidGameDirectory)
            {
                SetBanner(BannerKind.Bad, Icons.Cross, "CUPHEAD NOT FOUND", "Click Change and select Cuphead.exe in your Steam folder.");
            }
            else if (status.IsGameRunning)
            {
                SetBanner(BannerKind.Warn, Icons.Alert, "CUPHEAD IS RUNNING",
                    status.IsCoopHeadInstalled ? "Have fun! Close the game before repairing or uninstalling." : "Close the game to install CoopHead.");
            }
            else if (!status.IsCoopHeadInstalled)
            {
                SetBanner(BannerKind.Warn, Icons.Download, "READY TO INSTALL",
                    latestLabel != null
                        ? $"Installs {(status.IsBepInExInstalled ? string.Empty : "BepInEx and ")}CoopHead {latestLabel}."
                        : _isCheckingUpdates
                            ? "Checking GitHub for the latest CoopHead release..."
                            : "Connect to the internet to install BepInEx and CoopHead.",
                    releaseTip);
            }
            else if (_isCheckingUpdates)
            {
                SetBanner(BannerKind.Busy, Icons.Dots, "CHECKING FOR UPDATES", "Looking for the latest CoopHead release...");
            }
            else if (updateAvailable)
            {
                SetBanner(BannerKind.Warn, Icons.Download, "UPDATE AVAILABLE",
                    $"CoopHead {latestLabel} installs when you launch, or press Update now.", releaseTip);
            }
            else if (_latestRelease == null)
            {
                SetBanner(BannerKind.Good, Icons.Check, "READY TO PLAY",
                    "Couldn't check for updates, so the installed version will be used.", releaseTip);
            }
            else
            {
                SetBanner(BannerKind.Good, Icons.Check, "READY TO PLAY", "Everything is installed and up to date.", releaseTip);
            }

            PrimaryButtonText.Text = _primaryInstalls ? "INSTALL COOPHEAD" : "LAUNCH CUPHEAD";
            PrimaryIcon.Data = Geometry.Parse(_primaryInstalls ? "M7,0 L7,13 M1,8 L7,14 L13,8 M0,17 L14,17" : "M0,0 L14,8 L0,16 Z");
            PrimaryIcon.Fill = _primaryInstalls ? null : (Brush)FindResource("TextPrimary");
            PrimaryIcon.Stroke = _primaryInstalls ? (Brush)FindResource("TextPrimary") : null;
            PrimaryIcon.StrokeThickness = 2.4;

            bool canModify = !_isBusy && status.IsValidGameDirectory && !status.IsGameRunning;
            PrimaryButton.IsEnabled = !_isBusy && status.IsValidGameDirectory && (!_primaryInstalls || !status.IsGameRunning);
            RepairButton.IsEnabled = canModify && status.IsCoopHeadInstalled;
            UpdateButton.IsEnabled = canModify && status.IsCoopHeadInstalled && !_isCheckingUpdates;
            UpdateButtonText.Text = updateAvailable ? "UPDATE NOW" : "UPDATE";
            UpdateButton.ToolTip = updateAvailable
                ? $"Install CoopHead {latestLabel} now, without launching the game"
                : "Check GitHub for a newer CoopHead plugin and install it, without launching the game";
            UninstallButton.IsEnabled = canModify && (status.IsCoopHeadInstalled || status.IsBepInExInstalled);
            CheckUpdatesLink.IsEnabled = !_isBusy && !_isCheckingUpdates;
            UpdateStatusText.Text = _latestRelease != null
                ? $"Latest release: {Describe(_latestRelease).Replace("\n", " · ")}. Launcher v{InstallerVersion}."
                : $"Update check failed: {_updateCheckError ?? "offline"}. Launcher v{InstallerVersion}.";
        }

        // ===================== Actions =====================

        /// <summary>
        /// Downloads and installs the newest published CoopHead release (and BepInEx 5.4.23.6 if needed).
        /// </summary>
        private async Task InstallLatestAsync(string dir, bool forceBep)
        {
            Action<int, string> progress = (pct, msg) => Dispatcher.Invoke(() => SetProgress(pct, msg));

            SetProgress(5, "Checking GitHub for the latest CoopHead release...");
            UpdateManifest? manifest = await CheckForUpdatesAsync();

            if (manifest == null)
            {
                string reason = string.IsNullOrWhiteSpace(_updateCheckError) ? "offline" : _updateCheckError;
                string suffix = ModInstaller.Inspect(dir).IsCoopHeadInstalled
                    ? "\nYour current installation was left untouched."
                    : "\nConnect to the internet and try again.";
                throw new InvalidOperationException(
                    $"Could not reach GitHub to download the latest CoopHead build: {reason}{suffix}");
            }

            bool needsBepInEx = !ModInstaller.Inspect(dir).IsBepInExInstalled || forceBep;
            byte[] bepInExZipBytes = Array.Empty<byte>();
            if (needsBepInEx)
            {
                SetProgress(10, $"Downloading BepInEx {PluginUpdater.BepInExVersion} (x64)...");
                bepInExZipBytes = await _updater.DownloadAndVerifyBepInExAsync();
            }

            int total = Math.Max(1, manifest.Files.Count);
            int downloadStart = needsBepInEx ? 20 : 10;
            Dictionary<string, byte[]> files = await _updater.DownloadFilesAsync(
                manifest,
                // DownloadFilesAsync resumes on thread-pool threads (ConfigureAwait(false)), so marshal to the UI.
                (i, msg) => Dispatcher.Invoke(() => SetProgress(downloadStart + ((60 - downloadStart) * i / total), msg)));

            await Task.Run(() => ModInstaller.Install(dir, bepInExZipBytes, files, manifest, forceBep, progress));
        }

        private void Primary_Click(object sender, RoutedEventArgs e)
        {
            if (_primaryInstalls)
            {
                Install_Click(sender, e);
            }
            else
            {
                Launch_Click(sender, e);
            }
        }

        private async void Install_Click(object sender, RoutedEventArgs e)
        {
            string dir = GamePathBox.Text.Trim();
            bool forceBep = ForceBepCheck.IsChecked == true;

            SetBusy(true, ModInstaller.Inspect(dir).IsCoopHeadInstalled ? "REPAIRING..." : "INSTALLING...", 5, "Preparing CoopHead...");
            try
            {
                await InstallLatestAsync(dir, forceBep);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "CoopHead", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetBusy(false);
            }
        }

        /// <summary>Standalone update: fetch the newest release and install it if needed, without launching.</summary>
        private async void Update_Click(object sender, RoutedEventArgs e)
        {
            string dir = GamePathBox.Text.Trim();
            SetBusy(true, "CHECKING FOR UPDATES...", 5, "Asking GitHub for the latest CoopHead release...");
            string? result = null;
            try
            {
                UpdateManifest? latest = await CheckForUpdatesAsync();
                if (latest == null)
                {
                    throw new InvalidOperationException("Could not reach GitHub: " + (_updateCheckError ?? "offline") +
                        "\nYour current installation was left untouched.");
                }
                if (PluginUpdater.IsInstalledUpToDate(dir, latest))
                {
                    result = $"CoopHead v{PluginUpdater.FormatBuildLabel(latest)} is already the latest version.";
                }
                else
                {
                    _busyTitle = "UPDATING...";
                    await InstallLatestAsync(dir, forceBep: false);
                    result = $"CoopHead updated to v{PluginUpdater.FormatBuildLabel(latest)}.";
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "CoopHead", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetBusy(false);
            }
            if (result != null)
            {
                MessageBox.Show(this, result, "CoopHead", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private async void Uninstall_Click(object sender, RoutedEventArgs e)
        {
            string dir = GamePathBox.Text.Trim();
            bool removeBep = RemoveBepCheck.IsChecked == true;

            SetBusy(true, "UNINSTALLING...", 10, "Removing CoopHead...");
            try
            {
                await Task.Run(() => ModInstaller.Uninstall(
                    dir,
                    removeBep,
                    (pct, msg) => Dispatcher.Invoke(() => SetProgress(pct, msg))));
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "CoopHead", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetBusy(false);
            }
        }

        private async void Launch_Click(object sender, RoutedEventArgs e) => await LaunchAsync(lobbyToJoin: null);

        /// <summary>
        /// Started by the in-game update window ("--update-and-launch [--connect-lobby ID]"): waits for the
        /// game it just closed to exit, updates the plugin, restarts Cuphead (rejoining the Steam lobby the
        /// player was invited to, if any) and closes the launcher.
        /// </summary>
        public async Task UpdateAndLaunchFromGameAsync(string? lobbyToJoin)
        {
            string dir = GamePathBox.Text.Trim();
            SetBusy(true, "WAITING FOR CUPHEAD...", 5, "Waiting for Cuphead to close...");
            for (int i = 0; i < 60 && ModInstaller.Inspect(dir).IsGameRunning; i++)
            {
                await Task.Delay(500);
            }
            SetBusy(false);
            if (ModInstaller.Inspect(dir).IsGameRunning)
            {
                MessageBox.Show(this, "Cuphead is still running. Close it, then press Launch Cuphead to update.",
                    "CoopHead", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (await LaunchAsync(lobbyToJoin))
            {
                Close();
            }
        }

        private async Task<bool> LaunchAsync(string? lobbyToJoin)
        {
            string dir = GamePathBox.Text.Trim();
            InstallStatus status = ModInstaller.Inspect(dir);
            if (status.IsCoopHeadInstalled && !status.IsGameRunning)
            {
                SetBusy(true, "GETTING READY...", 5, "Checking for CoopHead updates...");
                try
                {
                    UpdateManifest? latest = await CheckForUpdatesAsync();
                    if (latest != null && !PluginUpdater.IsInstalledUpToDate(dir, latest))
                    {
                        _busyTitle = "UPDATING...";
                        await InstallLatestAsync(dir, forceBep: false);
                    }
                    SetProgress(100, "Launching Cuphead...");
                }
                catch (Exception ex)
                {
                    MessageBoxResult choice = MessageBox.Show(this,
                        "Could not update CoopHead:\n" + ex.Message + "\n\nLaunch Cuphead with the currently installed version anyway?",
                        "CoopHead", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                    if (choice != MessageBoxResult.Yes)
                    {
                        return false;
                    }
                }
                finally
                {
                    SetBusy(false);
                }
            }

            // steam://run/<app>//<args> passes launch options, so an invited player lands back in the lobby.
            string url = string.IsNullOrEmpty(lobbyToJoin)
                ? "steam://rungameid/" + SteamLibraryLocator.CupheadAppId
                : "steam://run/" + SteamLibraryLocator.CupheadAppId + "//+connect_lobby%20" + Uri.EscapeDataString(lobbyToJoin);
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not launch Steam: " + ex.Message, "CoopHead", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
        }

        private void AdvancedToggle_Click(object sender, RoutedEventArgs e)
        {
            bool show = AdvancedPanel.Visibility != Visibility.Visible;
            AdvancedPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            AdvancedToggleText.Text = show ? "Advanced options ▾" : "Advanced options ▸";
        }

        private async void CheckUpdates_Click(object sender, RoutedEventArgs e) => await CheckForUpdatesAsync();

        private void GitHub_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo(GitHubUrl) { UseShellExecute = true });
            }
            catch
            {
                // No browser registered; nothing useful to do.
            }
        }

        // ===================== Busy / progress =====================

        private void SetBusy(bool busy, string? title = null, int progress = -1, string? status = null)
        {
            _isBusy = busy;
            GamePathBox.IsEnabled = !busy;
            ForceBepCheck.IsEnabled = !busy;
            RemoveBepCheck.IsEnabled = !busy;
            ProgressPanel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            if (busy)
            {
                _busyTitle = title ?? "WORKING...";
                InstallProgressBar.Value = 0;
                if (progress >= 0 && status != null)
                {
                    SetProgress(progress, status);
                }
            }
            RefreshStatus();
        }

        private void SetProgress(int percent, string message)
        {
            InstallProgressBar.Value = percent;
            ProgressPercentText.Text = percent > 0 ? percent + "%" : string.Empty;
            if (_isBusy)
            {
                SetBanner(BannerKind.Busy, Icons.Dots, _busyTitle, message);
            }
        }
    }
}
