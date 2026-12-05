using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CoopHead.Core.Installer;
using CoopHead.Launcher.Services;

namespace CoopHead.Launcher.ViewModels
{
    public enum BannerKind
    {
        Good,
        Warn,
        Bad,
        Busy
    }

    public sealed class ReleasePickerEntry
    {
        public string Tag { get; init; } = string.Empty;
        public string Label { get; init; } = string.Empty;
        public override string ToString() => Label;
    }

    public sealed class LauncherViewModel : INotifyPropertyChanged
    {
        private readonly IPlatformDriver _driver;
        private readonly HttpClient _http;
        private readonly PluginUpdater _updater;

        private string _cupheadDir = string.Empty;
        private InstallStatus _status = new InstallStatus();
        private bool _isBusy;
        private bool _isCheckingUpdates;
        private string _busyTitle = "WORKING...";
        private string _busySubtitle = string.Empty;
        private int _progressPercent;

        private UpdateManifest? _latestRelease;
        private UpdateManifest? _selectedRelease;
        private string _selectedReleaseTag = LauncherPreferences.LoadSelectedReleaseTag();
        private IReadOnlyList<string> _availableReleaseTags = Array.Empty<string>();
        private bool _releaseTagsLoaded;
        private string? _updateCheckError;
        private bool _includeBeta = ReleaseChannel.IncludeBeta();
        private bool _includeAlpha = ReleaseChannel.IncludeAlpha();
        private bool _suppressSelectionUpdate;

        private bool _forceReinstallBepInEx;
        private bool _removeBepInExOnUninstall;
        private bool _swapTwinRoles;
        private bool _showOptions;
        private LauncherAppearance _appearance = LauncherPreferences.LoadAppearance();
        private string _toastMessage = string.Empty;
        private bool _hasToast;

        public LauncherViewModel(IPlatformDriver? driver = null, HttpClient? httpClient = null)
        {
            _driver = driver ?? PlatformDrivers.Current;
            _http = httpClient ?? PluginUpdater.CreateDefaultHttpClient();
            _updater = new PluginUpdater(_http);
            ReleaseChoices.Add(new ReleasePickerEntry { Tag = string.Empty, Label = "Latest (auto-update)" });
            SelectedReleaseChoice = ReleaseChoices[0];
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        public event Action<LauncherAppearance>? AppearanceChanged;
        public event Func<string, string, Task<bool>>? ConfirmPrompt;
        public event Func<string, string, Task>? AlertPrompt;
        public event Func<Task<string?>>? BrowseFolderPrompt;
        public event Func<string, Task>? CopyClipboard;
        public event Action? RequestClose;

        public IPlatformDriver Driver => _driver;
        public string PlatformLabel => _driver.PlatformDisplayName;
        public string LauncherVersion => PlatformLauncherActions.GetCurrentLauncherVersion();
        public bool IsMacOS => _driver.Platform == CupheadPlatform.MacOS;
        public bool IsLinux => _driver.Platform == CupheadPlatform.LinuxProton;
        public bool IsWindows => _driver.Platform == CupheadPlatform.Windows;
        public bool UseNativeMacTitlebar => IsMacOS;
        public bool ShowCustomTitlebarControls => !IsMacOS;
        public bool SupportsTwinTest => _driver.SupportsTwinTest;
        public string BepInExCardTitle => _driver.BepInExSpec.DisplayLabel;
        public string OverlayShortcutText => IsMacOS ? "Fn+F9" : "F9";
        public string SteamLaunchOptionCommand => _driver.GetSteamLaunchOption(_cupheadDir) ?? string.Empty;
        public bool HasSteamLaunchOption => !string.IsNullOrWhiteSpace(SteamLaunchOptionCommand);
        public string SteamLaunchOptionTitle => IsLinux
            ? "REQUIRED STEAM PROTON LAUNCH OPTION"
            : "OPTIONAL STEAM PLAY BUTTON LAUNCH OPTION";

        public ObservableCollection<ReleasePickerEntry> ReleaseChoices { get; } = new();

        private ReleasePickerEntry? _selectedReleaseChoice;
        public ReleasePickerEntry? SelectedReleaseChoice
        {
            get => _selectedReleaseChoice;
            set
            {
                if (ReferenceEquals(_selectedReleaseChoice, value) || value == null)
                {
                    return;
                }
                _selectedReleaseChoice = value;
                OnPropertyChanged();
                if (!_suppressSelectionUpdate)
                {
                    _ = OnUserChangedSelectedReleaseAsync(value.Tag);
                }
            }
        }

        public string CupheadDir
        {
            get => _cupheadDir;
            set
            {
                string normalized = _driver.NormalizeSelection(value ?? string.Empty);
                if (_cupheadDir == normalized)
                {
                    return;
                }
                _cupheadDir = normalized;
                if (_driver.IsValidCupheadDirectory(normalized))
                {
                    LauncherPreferences.SaveCupheadDirectory(normalized);
                }
                OnPropertyChanged();
                OnPropertyChanged(nameof(DisplayCupheadPath));
                OnPropertyChanged(nameof(SteamLaunchOptionCommand));
                OnPropertyChanged(nameof(HasSteamLaunchOption));
                RefreshStatus();
            }
        }

        public string DisplayCupheadPath => string.IsNullOrWhiteSpace(_cupheadDir)
            ? string.Empty
            : PlatformLauncherActions.FormatDisplayPath(_cupheadDir);

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (_isBusy == value) return;
                _isBusy = value;
                OnPropertyChanged();
                RefreshDerivedProperties();
            }
        }

        public bool IsCheckingUpdates
        {
            get => _isCheckingUpdates;
            private set
            {
                if (_isCheckingUpdates == value) return;
                _isCheckingUpdates = value;
                OnPropertyChanged();
                RefreshDerivedProperties();
            }
        }

        public int ProgressPercent
        {
            get => _progressPercent;
            private set
            {
                _progressPercent = Math.Clamp(value, 0, 100);
                OnPropertyChanged();
                OnPropertyChanged(nameof(ProgressPercentText));
            }
        }

        public string ProgressPercentText => $"{_progressPercent}%";

        public bool IncludeBeta
        {
            get => _includeBeta;
            set
            {
                if (_includeBeta == value) return;
                _includeBeta = value;
                LauncherPreferences.SetIncludeBetaAndSync(value, _cupheadDir, _driver);
                OnPropertyChanged();
                _ = OnChannelToggledAsync();
            }
        }

        public bool IncludeAlpha
        {
            get => _includeAlpha;
            set
            {
                if (_includeAlpha == value) return;
                _includeAlpha = value;
                ReleaseChannel.SetIncludeAlpha(value);
                if (!value && PluginUpdater.IsAlphaTag(_selectedReleaseTag))
                {
                    _selectedReleaseTag = string.Empty;
                    LauncherPreferences.SaveSelectedReleaseTag(string.Empty);
                }
                OnPropertyChanged();
                _ = OnChannelToggledAsync();
            }
        }

        public bool ForceReinstallBepInEx
        {
            get => _forceReinstallBepInEx;
            set { _forceReinstallBepInEx = value; OnPropertyChanged(); }
        }

        public bool RemoveBepInExOnUninstall
        {
            get => _removeBepInExOnUninstall;
            set { _removeBepInExOnUninstall = value; OnPropertyChanged(); }
        }

        public bool SwapTwinRoles
        {
            get => _swapTwinRoles;
            set { _swapTwinRoles = value; OnPropertyChanged(); }
        }

        public bool ShowOptions
        {
            get => _showOptions;
            set
            {
                if (_showOptions == value) return;
                _showOptions = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(OptionsToggleLabel));
            }
        }

        public string OptionsToggleLabel => _showOptions ? "Hide options ▾" : "Options ▸";

        public LauncherAppearance Appearance
        {
            get => _appearance;
            set
            {
                if (_appearance == value) return;
                _appearance = value;
                LauncherPreferences.SaveAppearance(value);
                OnPropertyChanged();
                OnPropertyChanged(nameof(AppearanceIndex));
                AppearanceChanged?.Invoke(value);
            }
        }

        public int AppearanceIndex
        {
            get => (int)_appearance;
            set => Appearance = (LauncherAppearance)Math.Clamp(value, 0, 2);
        }

        public string ToastMessage
        {
            get => _toastMessage;
            private set { _toastMessage = value; OnPropertyChanged(); }
        }

        public bool HasToast
        {
            get => _hasToast;
            private set { _hasToast = value; OnPropertyChanged(); }
        }

        // Derived presentation properties
        public BannerKind CurrentBannerKind { get; private set; } = BannerKind.Busy;
        public string BannerTitle { get; private set; } = "CHECKING...";
        public string BannerSubtitle { get; private set; } = "Looking for Cuphead and CoopHead releases.";
        public string? BannerToolTip { get; private set; }
        public string VersionBadgeText { get; private set; } = "v0.0.0";
        public string VersionBadgeToolTip { get; private set; } = string.Empty;
        public string ValidationMessage { get; private set; } = string.Empty;
        public bool HasValidationMessage => !string.IsNullOrEmpty(ValidationMessage);
        public bool ShowBannerLocate => !_isBusy && !_status.IsValidGameDirectory;
        public bool ValidationIsWarning { get; private set; }
        public string BepStatusText { get; private set; } = "—";
        public string ModStatusText { get; private set; } = "—";
        public bool IsBepGood { get; private set; }
        public bool IsBepWarn { get; private set; }
        public bool IsBepNeutral => !IsBepGood && !IsBepWarn;
        public bool IsModGood { get; private set; }
        public bool IsModWarn { get; private set; }
        public bool IsModNeutral => !IsModGood && !IsModWarn;
        public bool IsInstallAction => PrimaryInstalls;
        public bool IsLaunchAction => !PrimaryInstalls;

        public bool PrimaryInstalls => _status.IsValidGameDirectory && !_status.IsCoopHeadInstalled;
        public string PrimaryButtonText => PrimaryInstalls ? "INSTALL COOPHEAD" : "LAUNCH CUPHEAD";
        public bool CanPrimaryExecute => !_isBusy && _status.IsValidGameDirectory && (!PrimaryInstalls || !_status.IsGameRunning);
        public bool CanModifyInstall => !_isBusy && _status.IsValidGameDirectory && !_status.IsGameRunning;
        public bool CanRepair => CanModifyInstall && _status.IsCoopHeadInstalled;
        public bool CanUpdate => CanModifyInstall && _status.IsCoopHeadInstalled && !_isCheckingUpdates;
        public bool CanUninstall => CanModifyInstall && (_status.IsCoopHeadInstalled || _status.IsBepInExInstalled);
        public bool CanTwinTest => SupportsTwinTest && !_isBusy && _status.IsValidGameDirectory && _status.IsBepInExInstalled && _status.IsCoopHeadInstalled;
        public bool CanCheckUpdates => !_isBusy && !_isCheckingUpdates;
        public string UpdateButtonText { get; private set; } = "UPDATE";
        public string UpdateButtonToolTip { get; private set; } = string.Empty;
        public string UpdateStatusSummary { get; private set; } = string.Empty;

        public async Task InitializeAsync(bool autoUpdateAndLaunch = false, string? lobbyToJoin = null)
        {
            AutoDetectCuphead();
            RefreshStatus();

            if (autoUpdateAndLaunch)
            {
                await UpdateAndLaunchFromGameAsync(lobbyToJoin);
                return;
            }

            await CheckForUpdatesAsync(refreshVersions: true);

            if (!string.IsNullOrEmpty(_selectedReleaseTag) && !_availableReleaseTags.Contains(_selectedReleaseTag))
            {
                RefreshReleasePicker();
            }

            await CheckSelfUpdateAsync();
        }

        public void AutoDetectCuphead()
        {
            string? saved = LauncherPreferences.LoadSavedCupheadDirectory();
            if (!string.IsNullOrWhiteSpace(saved) && _driver.IsValidCupheadDirectory(saved))
            {
                _cupheadDir = saved;
                OnPropertyChanged(nameof(CupheadDir));
                OnPropertyChanged(nameof(DisplayCupheadPath));
                OnPropertyChanged(nameof(SteamLaunchOptionCommand));
                OnPropertyChanged(nameof(HasSteamLaunchOption));
                return;
            }

            string detected = SteamLibraryLocator.FindCupheadDirectory(_driver);
            if (!string.IsNullOrWhiteSpace(detected))
            {
                _cupheadDir = detected;
                OnPropertyChanged(nameof(CupheadDir));
                OnPropertyChanged(nameof(DisplayCupheadPath));
                OnPropertyChanged(nameof(SteamLaunchOptionCommand));
                OnPropertyChanged(nameof(HasSteamLaunchOption));
            }
        }

        public void RefreshStatus()
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(RefreshStatus);
                return;
            }
            _status = ModInstaller.Inspect(_cupheadDir, _driver);
            if (_driver.Platform == CupheadPlatform.LinuxProton && _status.IsValidGameDirectory)
            {
                LauncherPreferences.SetIncludeBetaAndSync(_includeBeta, _cupheadDir, _driver);
            }
            RefreshDerivedProperties();
        }

        public async Task BrowseCupheadAsync()
        {
            if (BrowseFolderPrompt == null)
            {
                return;
            }
            string? chosen = await BrowseFolderPrompt();
            if (!string.IsNullOrWhiteSpace(chosen))
            {
                CupheadDir = chosen;
            }
        }

        public async Task CopySteamLaunchOptionAsync()
        {
            if (string.IsNullOrWhiteSpace(SteamLaunchOptionCommand) || CopyClipboard == null)
            {
                return;
            }
            await CopyClipboard(SteamLaunchOptionCommand);
            ShowToast("Steam Launch Option copied to clipboard.");
        }

        public async Task ExecutePrimaryAsync()
        {
            if (PrimaryInstalls)
            {
                await InstallOrRepairAsync(forceBepOverride: false);
            }
            else
            {
                await LaunchAsync(lobbyToJoin: null);
            }
        }

        public async Task InstallOrRepairAsync(bool? forceBepOverride = null)
        {
            string dir = _cupheadDir;
            bool forceBep = forceBepOverride ?? _forceReinstallBepInEx;
            bool wasInstalled = ModInstaller.Inspect(dir, _driver).IsCoopHeadInstalled;
            SetBusy(true, wasInstalled ? "REPAIRING..." : "INSTALLING...", 5, "Preparing CoopHead...");
            try
            {
                await InstallSelectedInternalAsync(dir, forceBep, selected: _selectedRelease);
            }
            catch (Exception ex)
            {
                await ShowAlertAsync("CoopHead", ex.Message);
            }
            finally
            {
                SetBusy(false);
            }
        }

        public async Task UpdateNowAsync()
        {
            string dir = _cupheadDir;
            SetBusy(true, "CHECKING...", 5, "Checking GitHub for releases...");
            string? message = null;
            try
            {
                UpdateManifest? selected = await CheckForUpdatesAsync(refreshVersions: true);
                if (selected == null)
                {
                    message = "Could not reach GitHub: " + (_updateCheckError ?? "no response");
                }
                else if (IsSelectedReleaseInstalled(dir, ModInstaller.Inspect(dir, _driver), selected))
                {
                    message = $"CoopHead {PluginUpdater.FormatPrefixedLabel(selected)} is already installed.";
                }
                else
                {
                    SetBusy(true, "UPDATING...", 10, $"Downloading CoopHead {PluginUpdater.FormatPrefixedLabel(selected)}...");
                    await InstallSelectedInternalAsync(dir, _forceReinstallBepInEx, selected);
                    message = string.IsNullOrEmpty(_selectedReleaseTag)
                        ? $"CoopHead updated to {PluginUpdater.FormatPrefixedLabel(selected)}!"
                        : $"CoopHead switched to {PluginUpdater.FormatPrefixedLabel(selected)}.";
                }
            }
            catch (Exception ex)
            {
                message = ex.Message;
            }
            finally
            {
                SetBusy(false);
            }

            if (message != null)
            {
                await ShowAlertAsync("CoopHead", message);
            }
        }

        public async Task UninstallAsync()
        {
            string title = _removeBepInExOnUninstall ? "Uninstall CoopHead & BepInEx?" : "Uninstall CoopHead Plugin?";
            string body = _removeBepInExOnUninstall
                ? "This removes the CoopHead plugin and all BepInEx loader files from your Cuphead folder."
                : "This removes the CoopHead plugin while keeping BepInEx intact.";
            if (ConfirmPrompt != null && !await ConfirmPrompt(title, body))
            {
                return;
            }

            string dir = _cupheadDir;
            SetBusy(true, "UNINSTALLING...", 10, "Removing CoopHead...");
            try
            {
                await Task.Run(() => ModInstaller.Uninstall(
                    dir,
                    _removeBepInExOnUninstall,
                    (pct, msg) => RunOnUi(() => SetProgress(pct, msg)),
                    _driver));
            }
            catch (Exception ex)
            {
                await ShowAlertAsync("CoopHead", ex.Message);
            }
            finally
            {
                SetBusy(false);
            }
        }

        public async Task LaunchTwinTestAsync()
        {
            try
            {
                PlatformLauncherActions.LaunchTwinTest(_cupheadDir, _driver, _swapTwinRoles);
                ShowToast("Launched 2 local Cuphead windows (Twin Test).");
                await Task.Delay(800);
                RefreshStatus();
            }
            catch (Exception ex)
            {
                await ShowAlertAsync("Twin Test", ex.Message);
            }
        }

        public void OpenLogs()
        {
            if (_status.IsValidGameDirectory)
            {
                PlatformLauncherActions.OpenBepInExLog(_cupheadDir);
            }
        }

        public void OpenGitHub() => PlatformLauncherActions.OpenUrl(PlatformLauncherActions.GitHubUrl);

        public async Task<UpdateManifest?> CheckForUpdatesAsync(bool refreshVersions = false)
        {
            if (IsCheckingUpdates)
            {
                return _selectedRelease;
            }

            IsCheckingUpdates = true;
            _updateCheckError = null;
            try
            {
                Task<UpdateManifest> latestTask = _updater.FetchLatestManifestAsync(_includeBeta);
                Task<IReadOnlyList<string>>? tagsTask = (refreshVersions || !_releaseTagsLoaded)
                    ? _updater.ListPublishedVersionTagsAsync(_includeBeta, _includeAlpha)
                    : null;

                _latestRelease = await latestTask;
                if (tagsTask != null)
                {
                    try
                    {
                        _availableReleaseTags = await tagsTask;
                        _releaseTagsLoaded = true;
                    }
                    catch
                    {
                        // Non-fatal: latest manifest still succeeded.
                    }
                }

                if (string.IsNullOrEmpty(_selectedReleaseTag))
                {
                    _selectedRelease = _latestRelease;
                }
                else if (string.Equals(_selectedReleaseTag, _latestRelease.Tag, StringComparison.Ordinal))
                {
                    _selectedRelease = _latestRelease;
                }
                else
                {
                    _selectedRelease = await _updater.FetchManifestForTagAsync(_selectedReleaseTag);
                }
            }
            catch (Exception ex)
            {
                _selectedRelease = null;
                _updateCheckError = ex.Message;
            }
            finally
            {
                RefreshReleasePicker();
                IsCheckingUpdates = false;
            }

            return _selectedRelease;
        }

        private async Task OnUserChangedSelectedReleaseAsync(string newTag)
        {
            _selectedReleaseTag = newTag;
            LauncherPreferences.SaveSelectedReleaseTag(_selectedReleaseTag);
            await CheckForUpdatesAsync(refreshVersions: false);
        }

        private async Task OnChannelToggledAsync()
        {
            _releaseTagsLoaded = false;
            await CheckForUpdatesAsync(refreshVersions: true);
        }

        private void RefreshReleasePicker()
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(RefreshReleasePicker);
                return;
            }
            _suppressSelectionUpdate = true;
            try
            {
                ReleaseChoices.Clear();
                string latestSuffix = _latestRelease != null
                    ? $" ({PluginUpdater.FormatPrefixedLabel(_latestRelease)})"
                    : string.Empty;
                var latestEntry = new ReleasePickerEntry
                {
                    Tag = string.Empty,
                    Label = "Latest" + latestSuffix + " — auto-update"
                };
                ReleaseChoices.Add(latestEntry);

                var tags = new List<string>(_availableReleaseTags);
                if (!string.IsNullOrEmpty(_selectedReleaseTag) && !tags.Contains(_selectedReleaseTag))
                {
                    tags.Add(_selectedReleaseTag);
                }

                foreach (string tag in tags)
                {
                    bool isLatest = _latestRelease != null && string.Equals(tag, _latestRelease.Tag, StringComparison.Ordinal);
                    bool isAlpha = PluginUpdater.IsAlphaTag(tag);
                    string label = isLatest
                        ? $"{tag} (latest)"
                        : isAlpha ? $"{tag} (alpha)" : tag;
                    ReleaseChoices.Add(new ReleasePickerEntry
                    {
                        Tag = tag,
                        Label = label
                    });
                }

                ReleasePickerEntry? match = ReleaseChoices.FirstOrDefault(x => string.Equals(x.Tag, _selectedReleaseTag, StringComparison.Ordinal));
                SelectedReleaseChoice = match ?? latestEntry;
            }
            finally
            {
                _suppressSelectionUpdate = false;
            }
        }

        private async Task InstallSelectedInternalAsync(string dir, bool forceBep, UpdateManifest? selected)
        {
            if (selected == null)
            {
                SetProgress(10, "Checking latest CoopHead release...");
                selected = string.IsNullOrEmpty(_selectedReleaseTag)
                    ? await _updater.FetchLatestManifestAsync(_includeBeta)
                    : await _updater.FetchManifestForTagAsync(_selectedReleaseTag);
                _selectedRelease = selected;
            }

            byte[] bepBytes = Array.Empty<byte>();
            bool needsBep = !ModInstaller.Inspect(dir, _driver).IsBepInExInstalled || forceBep;
            if (needsBep)
            {
                SetProgress(15, $"Downloading {_driver.BepInExSpec.DisplayLabel}...");
                bepBytes = await _updater.DownloadAndVerifyBepInExAsync(_driver.BepInExSpec);
            }

            Dictionary<string, byte[]> files = await _updater.DownloadFilesAsync(selected, (i, msg) =>
            {
                int pct = needsBep ? 40 + (i * 15) : 25 + (i * 25);
                RunOnUi(() => SetProgress(Math.Min(pct, 80), msg));
            });

            await Task.Run(() => ModInstaller.Install(
                dir,
                bepBytes,
                files,
                selected,
                forceBep,
                (pct, msg) => RunOnUi(() => SetProgress(pct, msg)),
                _driver));

            SetProgress(100, $"CoopHead {PluginUpdater.FormatBuildLabel(selected)} ready!");
        }

        private async Task<bool> LaunchAsync(string? lobbyToJoin)
        {
            string dir = _cupheadDir;
            InstallStatus status = ModInstaller.Inspect(dir, _driver);
            if (status.IsCoopHeadInstalled && !status.IsGameRunning)
            {
                SetBusy(true, "GETTING READY...", 5, "Checking for CoopHead updates...");
                try
                {
                    UpdateManifest? selected = await CheckForUpdatesAsync();
                    if (selected == null && !string.IsNullOrEmpty(_selectedReleaseTag))
                    {
                        throw new InvalidOperationException($"Pinned release {_selectedReleaseTag} is unavailable: {_updateCheckError ?? "offline"}");
                    }
                    if (selected != null && !IsSelectedReleaseInstalled(dir, status, selected))
                    {
                        SetBusy(true, "UPDATING...", 10, $"Downloading CoopHead {PluginUpdater.FormatBuildLabel(selected)}...");
                        await InstallSelectedInternalAsync(dir, forceBep: false, selected);
                    }
                    SetProgress(100, "Launching Cuphead...");
                }
                catch (Exception ex)
                {
                    bool launchAnyway = ConfirmPrompt != null && await ConfirmPrompt(
                        "Launch Installed Version?",
                        $"Could not update CoopHead:\n{ex.Message}\n\nLaunch Cuphead with the currently installed version anyway?");
                    if (!launchAnyway)
                    {
                        return false;
                    }
                }
                finally
                {
                    SetBusy(false);
                }
            }

            try
            {
                PlatformLauncherActions.LaunchCuphead(dir, _driver, lobbyToJoin);
                return true;
            }
            catch (Exception ex)
            {
                await ShowAlertAsync("Could Not Launch Steam/Cuphead", ex.Message);
                return false;
            }
        }

        public async Task UpdateAndLaunchFromGameAsync(string? lobbyToJoin)
        {
            string dir = _cupheadDir;
            SetBusy(true, "WAITING FOR CUPHEAD...", 5, "Waiting for Cuphead to close...");
            for (int i = 0; i < 60 && ModInstaller.Inspect(dir, _driver).IsGameRunning; i++)
            {
                await Task.Delay(500);
            }
            SetBusy(false);

            if (ModInstaller.Inspect(dir, _driver).IsGameRunning)
            {
                await ShowAlertAsync("CoopHead", "Cuphead is still running. Close it, then press Launch Cuphead to update.");
                return;
            }

            SetBusy(true, "WAITING FOR STEAM...", 10, "Letting Steam notice that Cuphead closed...");
            await Task.Delay(4000);
            SetBusy(false);

            if (!string.IsNullOrEmpty(lobbyToJoin))
            {
                PlatformLauncherActions.WritePendingLobby(lobbyToJoin, dir, _driver);
            }

            if (!await LaunchAsync(lobbyToJoin: null))
            {
                return;
            }

            SetBusy(true, "STARTING CUPHEAD...", 95, "Waiting for Cuphead to start...");
            bool started = false;
            for (int i = 0; i < 60 && !started; i++)
            {
                await Task.Delay(500);
                started = ModInstaller.Inspect(dir, _driver).IsGameRunning;
            }
            SetBusy(false);

            if (started)
            {
                RequestClose?.Invoke();
            }
            else
            {
                await ShowAlertAsync("CoopHead", "CoopHead is updated, but Cuphead did not start. Press Launch Cuphead to try again.");
            }
        }

        private async Task CheckSelfUpdateAsync()
        {
            try
            {
                PluginUpdater.InstallerAsset? latest = await _updater.FetchLatestInstallerAsync(_driver.LauncherAssetName, _includeBeta);
                if (latest == null)
                {
                    return;
                }
                if (!await PlatformLauncherActions.IsUpdateNeededForAssetAsync(_driver, latest))
                {
                    return;
                }
                if (ConfirmPrompt == null || !await ConfirmPrompt(
                    "Launcher Update Available",
                    $"A new CoopHead launcher is available ({latest.Tag}).\n\nDownload it and restart the launcher now?"))
                {
                    return;
                }

                string? targetPath = PlatformLauncherActions.GetRunningSelfBinaryPath(_driver);
                if (string.IsNullOrEmpty(targetPath))
                {
                    PlatformLauncherActions.OpenUrl(PluginUpdater.DefaultReleasesBaseUrl + "/latest");
                    return;
                }

                SetBusy(true, "UPDATING LAUNCHER...", 30, "Downloading the new launcher...");
                byte[] bytes = await _updater.DownloadInstallerAsync(latest);
                if (PlatformLauncherActions.ApplySelfUpdateAndSpawnRestart(_driver, bytes, targetPath))
                {
                    RequestClose?.Invoke();
                }
                else
                {
                    SetBusy(false);
                }
            }
            catch
            {
                SetBusy(false);
            }
        }

        private bool IsUpdateAvailable(InstallStatus status) =>
            status.IsCoopHeadInstalled &&
            _selectedRelease != null &&
            !IsSelectedReleaseInstalled(_cupheadDir, status, _selectedRelease);

        private static bool IsSelectedReleaseInstalled(string dir, InstallStatus status, UpdateManifest selected) =>
            status.InstalledManifest != null &&
            string.Equals(status.InstalledManifest.Tag, selected.Tag, StringComparison.Ordinal) &&
            PluginUpdater.IsInstalledUpToDate(dir, selected);

        private bool IsPinnedBehindLatest =>
            !string.IsNullOrEmpty(_selectedReleaseTag) &&
            _latestRelease != null &&
            PluginUpdater.IsPublishedVersionTag(_latestRelease.Tag) &&
            PluginUpdater.IsPublishedVersionTag(_selectedReleaseTag) &&
            Version.Parse(_latestRelease.Tag.AsSpan(1)) > Version.Parse(_selectedReleaseTag.AsSpan(1));

        private void RefreshDerivedProperties()
        {
            bool updateAvailable = _status.IsValidGameDirectory && IsUpdateAvailable(_status);
            string? latestLabel = _latestRelease != null ? PluginUpdater.FormatPrefixedLabel(_latestRelease) : null;
            string? selectedLabel = _selectedRelease != null
                ? PluginUpdater.FormatPrefixedLabel(_selectedRelease)
                : string.IsNullOrEmpty(_selectedReleaseTag) ? null : _selectedReleaseTag;
            string? releaseTip = _selectedRelease != null ? "Selected release\n" + Describe(_selectedRelease) : _updateCheckError;

            // Version badge
            if (_status.InstalledManifest != null)
            {
                VersionBadgeText = PluginUpdater.FormatPrefixedLabel(_status.InstalledManifest);
                VersionBadgeToolTip = "Installed plugin\n" + Describe(_status.InstalledManifest);
            }
            else if (_status.IsCoopHeadInstalled && !string.IsNullOrEmpty(_status.InstalledPluginVersion))
            {
                VersionBadgeText = "v" + PluginUpdater.TrimBuildMetadata(_status.InstalledPluginVersion);
                VersionBadgeToolTip = "Locally built CoopHead plugin.";
            }
            else
            {
                VersionBadgeText = "Launcher v" + LauncherVersion;
                VersionBadgeToolTip = $"CoopHead Launcher v{LauncherVersion}";
            }

            // Validation message
            if (!_status.IsValidGameDirectory)
            {
                ValidationMessage = string.IsNullOrEmpty(_cupheadDir)
                    ? "Cuphead wasn't found automatically. Click Locate… and select your Cuphead folder."
                    : IsMacOS
                        ? "Cuphead.app game data (Assembly-CSharp.dll) not found in this folder."
                        : "Cuphead.exe / Assembly-CSharp.dll not found in this folder.";
                ValidationIsWarning = false;
            }
            else if (_status.IsGameRunning)
            {
                ValidationMessage = "Cuphead is running. Close the game to install, repair, or uninstall.";
                ValidationIsWarning = true;
            }
            else
            {
                ValidationMessage = string.Empty;
                ValidationIsWarning = false;
            }

            // Component status
            if (!_status.IsValidGameDirectory)
            {
                BepStatusText = "—";
                ModStatusText = "—";
                IsBepGood = IsBepWarn = IsModGood = IsModWarn = false;
            }
            else
            {
                IsBepGood = _status.IsBepInExInstalled;
                IsBepWarn = !_status.IsBepInExInstalled;
                BepStatusText = _status.IsBepInExInstalled ? "Installed" : "Will be installed";

                string installed = _status.InstalledManifest != null
                    ? PluginUpdater.FormatPrefixedLabel(_status.InstalledManifest)
                    : "v" + PluginUpdater.TrimBuildMetadata(_status.InstalledPluginVersion);
                if (!_status.IsCoopHeadInstalled)
                {
                    ModStatusText = selectedLabel != null ? $"Not installed · {selectedLabel} selected" : "Not installed";
                    IsModGood = false;
                    IsModWarn = true;
                }
                else if (updateAvailable)
                {
                    ModStatusText = $"{installed} → {selectedLabel}";
                    IsModGood = false;
                    IsModWarn = true;
                }
                else if (IsPinnedBehindLatest)
                {
                    ModStatusText = $"{installed} · pinned; {latestLabel} available";
                    IsModGood = false;
                    IsModWarn = true;
                }
                else if (_selectedRelease != null)
                {
                    ModStatusText = $"{installed} · {(string.IsNullOrEmpty(_selectedReleaseTag) ? "latest" : "pinned")}";
                    IsModGood = true;
                    IsModWarn = false;
                }
                else
                {
                    ModStatusText = installed;
                    IsModGood = true;
                    IsModWarn = false;
                }
            }

            // Banner
            if (_isBusy)
            {
                CurrentBannerKind = BannerKind.Busy;
                BannerTitle = _busyTitle;
                BannerSubtitle = _busySubtitle;
                BannerToolTip = null;
            }
            else if (!_status.IsValidGameDirectory)
            {
                CurrentBannerKind = BannerKind.Bad;
                BannerTitle = "CUPHEAD NOT FOUND";
                BannerSubtitle = IsMacOS
                    ? "Click Locate… and pick Cuphead.app or its parent Steam folder."
                    : "Click Locate… and pick your Cuphead folder.";
                BannerToolTip = null;
            }
            else if (_status.IsGameRunning)
            {
                CurrentBannerKind = BannerKind.Warn;
                BannerTitle = "CUPHEAD IS RUNNING";
                BannerSubtitle = _status.IsCoopHeadInstalled
                    ? "Have fun! Close the game before repairing or uninstalling."
                    : "Close the game to install CoopHead.";
                BannerToolTip = null;
            }
            else if (!_status.IsCoopHeadInstalled)
            {
                CurrentBannerKind = BannerKind.Warn;
                BannerTitle = "READY TO INSTALL";
                BannerSubtitle = _selectedRelease != null
                    ? IsPinnedBehindLatest
                        ? $"Installs {selectedLabel}; newer {latestLabel} is available. Choose Latest to update."
                        : $"Installs {(_status.IsBepInExInstalled ? string.Empty : "BepInEx and ")}CoopHead {selectedLabel}."
                    : _isCheckingUpdates
                        ? "Checking GitHub for CoopHead releases..."
                        : $"Connect to GitHub to install CoopHead {selectedLabel ?? "Latest"}.";
                BannerToolTip = releaseTip;
            }
            else if (_isCheckingUpdates)
            {
                CurrentBannerKind = BannerKind.Busy;
                BannerTitle = "CHECKING FOR UPDATES";
                BannerSubtitle = "Looking for CoopHead releases...";
                BannerToolTip = null;
            }
            else if (updateAvailable)
            {
                CurrentBannerKind = BannerKind.Warn;
                BannerTitle = string.IsNullOrEmpty(_selectedReleaseTag) ? "UPDATE AVAILABLE" : "VERSION CHANGE AVAILABLE";
                BannerSubtitle = IsPinnedBehindLatest
                    ? $"{selectedLabel} installs when you launch. {latestLabel} is newer and stays optional."
                    : $"CoopHead {selectedLabel} installs when you launch, or press Update now.";
                BannerToolTip = releaseTip;
            }
            else if (_selectedRelease == null && !string.IsNullOrEmpty(_selectedReleaseTag))
            {
                CurrentBannerKind = BannerKind.Warn;
                BannerTitle = "PINNED RELEASE UNAVAILABLE";
                BannerSubtitle = $"Could not check {_selectedReleaseTag}. The installed version will be used.";
                BannerToolTip = releaseTip;
            }
            else if (_selectedRelease == null)
            {
                CurrentBannerKind = BannerKind.Good;
                BannerTitle = "READY TO PLAY";
                BannerSubtitle = "Couldn't check for updates, so the installed version will be used.";
                BannerToolTip = releaseTip;
            }
            else if (IsPinnedBehindLatest)
            {
                CurrentBannerKind = BannerKind.Warn;
                BannerTitle = "NEWER RELEASE AVAILABLE";
                BannerSubtitle = $"Pinned to {selectedLabel}; {latestLabel} is available. Choose Latest to update.";
                BannerToolTip = releaseTip;
            }
            else
            {
                CurrentBannerKind = BannerKind.Good;
                BannerTitle = "READY TO PLAY";
                BannerSubtitle = string.IsNullOrEmpty(_selectedReleaseTag)
                    ? "Everything is installed and up to date."
                    : $"CoopHead {selectedLabel} is pinned and installed.";
                BannerToolTip = releaseTip;
            }

            UpdateButtonText = updateAvailable && !string.IsNullOrEmpty(_selectedReleaseTag)
                ? "SWITCH VERSION"
                : updateAvailable ? "UPDATE NOW" : "UPDATE";
            UpdateButtonToolTip = updateAvailable
                ? $"Install CoopHead {selectedLabel} now, without launching the game"
                : "Check the selected CoopHead version without launching the game";

            UpdateStatusSummary =
                $"Selected: {(string.IsNullOrEmpty(_selectedReleaseTag) ? "Latest" : _selectedReleaseTag)}. " +
                (!string.IsNullOrEmpty(_selectedReleaseTag) && _selectedRelease == null
                    ? $"Selected release check failed: {_updateCheckError ?? "offline"}. "
                    : string.Empty) +
                (_latestRelease != null
                    ? $"Latest: {Describe(_latestRelease).Replace("\n", " · ")}. "
                    : $"Latest check: {_updateCheckError ?? "offline"}. ") +
                $"Launcher v{LauncherVersion} ({PlatformLabel}).";

            OnPropertyChanged(nameof(CurrentBannerKind));
            OnPropertyChanged(nameof(BannerTitle));
            OnPropertyChanged(nameof(BannerSubtitle));
            OnPropertyChanged(nameof(BannerToolTip));
            OnPropertyChanged(nameof(VersionBadgeText));
            OnPropertyChanged(nameof(VersionBadgeToolTip));
            OnPropertyChanged(nameof(ValidationMessage));
            OnPropertyChanged(nameof(HasValidationMessage));
            OnPropertyChanged(nameof(ShowBannerLocate));
            OnPropertyChanged(nameof(ValidationIsWarning));
            OnPropertyChanged(nameof(BepStatusText));
            OnPropertyChanged(nameof(ModStatusText));
            OnPropertyChanged(nameof(IsBepGood));
            OnPropertyChanged(nameof(IsBepWarn));
            OnPropertyChanged(nameof(IsBepNeutral));
            OnPropertyChanged(nameof(IsModGood));
            OnPropertyChanged(nameof(IsModWarn));
            OnPropertyChanged(nameof(IsModNeutral));
            OnPropertyChanged(nameof(PrimaryInstalls));
            OnPropertyChanged(nameof(IsInstallAction));
            OnPropertyChanged(nameof(IsLaunchAction));
            OnPropertyChanged(nameof(PrimaryButtonText));
            OnPropertyChanged(nameof(CanPrimaryExecute));
            OnPropertyChanged(nameof(CanModifyInstall));
            OnPropertyChanged(nameof(CanRepair));
            OnPropertyChanged(nameof(CanUpdate));
            OnPropertyChanged(nameof(CanUninstall));
            OnPropertyChanged(nameof(CanTwinTest));
            OnPropertyChanged(nameof(CanCheckUpdates));
            OnPropertyChanged(nameof(UpdateButtonText));
            OnPropertyChanged(nameof(UpdateButtonToolTip));
            OnPropertyChanged(nameof(UpdateStatusSummary));
        }

        private void SetBusy(bool busy, string? title = null, int progress = 0, string? status = null)
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(() => SetBusy(busy, title, progress, status));
                return;
            }
            _isBusy = busy;
            if (!string.IsNullOrEmpty(title)) _busyTitle = title;
            if (status != null) _busySubtitle = status;
            if (busy) ProgressPercent = progress;
            OnPropertyChanged(nameof(IsBusy));
            RefreshDerivedProperties();
            if (!busy) RefreshStatus();
        }

        private void SetProgress(int percent, string message)
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(() => SetProgress(percent, message));
                return;
            }
            _busySubtitle = message;
            ProgressPercent = percent;
            RefreshDerivedProperties();
        }

        private static void RunOnUi(Action action)
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                action();
            }
            else
            {
                Dispatcher.UIThread.Post(action);
            }
        }

        private static string Describe(UpdateManifest m) =>
            $"CoopHead {PluginUpdater.FormatBuildLabel(m)}" +
            (string.IsNullOrEmpty(m.Commit) ? string.Empty : $" (commit {m.Commit})") +
            (m.PublishedUtc == default ? string.Empty : $"\nPublished {m.PublishedUtc.ToLocalTime():MMM d, yyyy 'at' h:mm tt}");

        private void ShowToast(string message)
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(() => ShowToast(message));
                return;
            }
            ToastMessage = message;
            HasToast = true;
            _ = Task.Run(async () =>
            {
                await Task.Delay(3000);
                Dispatcher.UIThread.Post(() =>
                {
                    if (ToastMessage == message)
                    {
                        HasToast = false;
                    }
                });
            });
        }

        private Task ShowAlertAsync(string title, string message)
        {
            if (AlertPrompt == null)
            {
                return Task.CompletedTask;
            }
            return Dispatcher.UIThread.CheckAccess()
                ? AlertPrompt(title, message)
                : Dispatcher.UIThread.InvokeAsync(() => AlertPrompt(title, message));
        }

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
