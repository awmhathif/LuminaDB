using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.Serialization;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using LuminaDB.App.Views;
using LuminaDB.Core;
using Microsoft.Win32;

namespace LuminaDB.App.ViewModels
{
    public sealed partial class MainViewModel
    {
        private DispatcherTimer _updateClock;
        private CancellationTokenSource _checkingUpdate;
        private UpdateRelease _offeredUpdate;
        private UpdateService _updater;
        private ICommand _checkForUpdates, _showUpdate, _openReleases;
        private bool _updateStopped;

        public ICommand CheckForUpdatesCommand => _checkForUpdates ??
            (_checkForUpdates = new AsyncCommand(() => CheckUpdatesAsync(true), () => !_updateStopped && _checkingUpdate == null));
        public ICommand ShowUpdateCommand => _showUpdate ??
            (_showUpdate = new RelayCommand(PresentUpdate, () => _offeredUpdate != null && !_updateStopped));
        public ICommand OpenReleasesCommand => _openReleases ??
            (_openReleases = new RelayCommand(() => OpenLink(UpdateService.ReleasesPage.AbsoluteUri)));

        public bool UpdateAvailable => _offeredUpdate != null;
        public string UpdateBadge => _offeredUpdate == null ? "" : "Update available · " + _offeredUpdate.Version.ToString(3);
        public string UpdateCheckLabel => _checkingUpdate != null ? "Checking…" : "Check for updates";
        private string _updateMessage;
        public string UpdateMessage { get => _updateMessage; private set => Set(ref _updateMessage, value); }

        public bool AutomaticUpdates
        {
            get => !AppSettings.DisableUpdateCheck;
            set
            {
                if (value == AutomaticUpdates) return;
                AppSettings.DisableUpdateCheck = !value;
                if (!TrySaveUpdateSettings())
                {
                    AppSettings.DisableUpdateCheck = value;
                    UpdateMessage = "Could not save that preference.";
                }
                OnPropertyChanged(nameof(AutomaticUpdates));
                if (!AutomaticUpdates && _automaticUpdateInFlight) _checkingUpdate?.Cancel();
            }
        }

        private bool _automaticUpdateInFlight;

        internal void StartUpdateChecks()
        {
            if (_updateClock != null || _updateStopped ||
                Environment.GetEnvironmentVariable("LUMINA_OFFSCREEN") == "1" ||
                Environment.GetCommandLineArgs().Any(x => string.Equals(x, "--smoke", StringComparison.OrdinalIgnoreCase))) return;
            _updateClock = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = TimeSpan.FromSeconds(8) };
            _updateClock.Tick += UpdateClock;
            _updateClock.Start();
        }

        private async void UpdateClock(object sender, EventArgs e)
        {
            if (_updateClock != null) _updateClock.Interval = TimeSpan.FromMinutes(10);
            await CheckUpdatesAsync(false);
        }

        internal void StopUpdateChecks()
        {
            _updateStopped = true;
            if (_updateClock != null)
            {
                _updateClock.Stop();
                _updateClock.Tick -= UpdateClock;
                _updateClock = null;
            }
            _checkingUpdate?.Cancel();
        }

        private bool TrySaveUpdateSettings()
        {
            try { SaveSettings(); return true; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException || ex is SerializationException)
            { AppLog.Error("saving update settings", ex); return false; }
        }

        private UpdateService Updater
        {
            get
            {
                if (_updater == null)
                {
                    var meta = typeof(MainViewModel).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>();
                    string Read(string key) => meta.FirstOrDefault(m => m.Key == key)?.Value;
                    _updater = new UpdateService(Read("LuminaUpdatePublicModulus"), Read("LuminaUpdatePublicExponent"));
                }
                return _updater;
            }
        }

        private async Task CheckUpdatesAsync(bool manual)
        {
            if (_updateStopped || _checkingUpdate != null) return;
            DateTime now = DateTime.UtcNow;
            if (!manual && (!AutomaticUpdates || !UpdateService.CheckDue(AppSettings.LastUpdateAttemptUtc.GetValueOrDefault(), now))) return;
            var previous = AppSettings.LastUpdateAttemptUtc;
            AppSettings.LastUpdateAttemptUtc = now;
            if (!TrySaveUpdateSettings())
            {
                AppSettings.LastUpdateAttemptUtc = previous;
                if (!manual) return; // No persistent throttle: don't silently contact the server every launch.
            }
            _automaticUpdateInFlight = !manual;
            var cts = new CancellationTokenSource();
            _checkingUpdate = cts;
            OnPropertyChanged(nameof(UpdateCheckLabel));
            CommandManager.InvalidateRequerySuggested();
            if (manual) UpdateMessage = "Checking GitHub for a stable release…";
            UpdateRelease result = null;
            try
            {
                var current = typeof(MainViewModel).Assembly.GetName().Version;
                result = await Updater.CheckAsync(current, cts.Token);
                if (_updateStopped || cts.IsCancellationRequested) return;
                bool skipped = result != null && result.Version.ToString(3) == AppSettings.SkippedVersion;
                SetOfferedUpdate(skipped ? null : result);
                if (manual)
                {
                    UpdateMessage = skipped ? "This version was skipped. You can still review it." :
                        result != null ? "A newer stable version is available." : "No newer stable release was found.";
                }
            }
            catch (Exception ex) when (IsUpdateFailure(ex))
            {
                if (manual && !_updateStopped)
                {
                    UpdateMessage = ex is UpdateFeedException ? ex.Message : "Couldn’t check for updates. Check your connection or open Releases.";
                    Toast(UpdateMessage);
                }
                return;
            }
            finally
            {
                _checkingUpdate = null;
                _automaticUpdateInFlight = false;
                cts.Dispose();
                OnPropertyChanged(nameof(UpdateCheckLabel));
                CommandManager.InvalidateRequerySuggested();
            }
            if (manual && !_updateStopped && result != null) PresentUpdate(result);
        }

        internal static bool IsUpdateFailure(Exception ex) => ex is HttpRequestException || ex is IOException ||
            ex is UnauthorizedAccessException || ex is OperationCanceledException || ex is ObjectDisposedException ||
            ex is InvalidOperationException || ex is SerializationException || ex is System.Xml.XmlException ||
            ex is System.Security.Cryptography.CryptographicException || ex is FormatException || ex is ArgumentException ||
            ex is System.ComponentModel.Win32Exception || ex is SecurityException || ex is NotSupportedException || ex is LuminaException;

        private void SetOfferedUpdate(UpdateRelease value)
        {
            _offeredUpdate = value;
            OnPropertyChanged(nameof(UpdateAvailable));
            OnPropertyChanged(nameof(UpdateBadge));
            CommandManager.InvalidateRequerySuggested();
        }

        private void PresentUpdate() => PresentUpdate(_offeredUpdate);

        private void PresentUpdate(UpdateRelease release)
        {
            var owner = Application.Current.MainWindow;
            if (release == null || owner == null || !owner.IsVisible) return;
            string arch = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432") ??
                Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE");
            string installer = UpdateService.InstallerFor(_boot.Windows, arch);
            var panel = new UpdateWindow(this, Updater, release, installer) { Owner = owner };
            panel.ShowDialog();
        }

        internal bool SkipUpdate(UpdateRelease release)
        {
            string previous = AppSettings.SkippedVersion;
            AppSettings.SkippedVersion = release.Version.ToString(3);
            if (!TrySaveUpdateSettings()) { AppSettings.SkippedVersion = previous; return false; }
            if (_offeredUpdate?.Version == release.Version) SetOfferedUpdate(null);
            UpdateMessage = "Skipped " + release.Version.ToString(3) + ". A different release can still appear.";
            return true;
        }

        internal bool CanInstallUpdate()
        {
            try
            {
                if (!string.Equals(TrimPath(Paths.Root), TrimPath(AppDomain.CurrentDomain.BaseDirectory), StringComparison.OrdinalIgnoreCase))
                    return false;
                var location = typeof(MainViewModel).Assembly.Location;
                if (!string.Equals(location, Path.Combine(TrimPath(Paths.Root), "LuminaDB.exe"), StringComparison.OrdinalIgnoreCase))
                    return false;
                const string id = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{6A1F3C52-9D4E-4B7A-8E21-5C0D7B9A4F13}_is1";
                foreach (var view in Environment.Is64BitOperatingSystem ? new[] { RegistryView.Registry32, RegistryView.Registry64 } : new[] { RegistryView.Registry32 })
                {
                    using (var hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, view))
                    using (var record = hkcu.OpenSubKey(id))
                    {
                        var installed = record?.GetValue("InstallLocation") as string;
                        if (!string.IsNullOrWhiteSpace(installed) &&
                            string.Equals(TrimPath(installed), TrimPath(Paths.Root), StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                }
            }
            catch (Exception ex) when (IsUpdateFailure(ex)) { AppLog.Error("reading the installer location", ex); }
            return false;
        }

        private static string TrimPath(string location) => Path.GetFullPath(location).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        internal async Task PrepareUpdateServersAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!CanInstallUpdate()) throw new InvalidOperationException("An in-place upgrade requires a registered installation.");
            if (IsBusy || WebBusy) throw new InvalidOperationException("Wait for the local servers to finish their current operation.");
            if (_server != null && IsRunning) await BackUpOnCloseAsync();
            ct.ThrowIfCancellationRequested();
            EndNearby();
            await StopWebAsync();
            if (_web != null && _web.State != Core.Web.WebState.Stopped)
                throw new InvalidOperationException("The web server could not stop. Setup was not opened.");
            ct.ThrowIfCancellationRequested();
            if (_server != null && _server.State != ServerState.Stopped)
            {
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    deadline.CancelAfter(TimeSpan.FromSeconds(40));
                    await _server.StopAsync(deadline.Token, allowForce: false);
                }
                if (_server.State != ServerState.Stopped)
                    throw new InvalidOperationException("MariaDB is still open. Setup was not opened.");
                ResetLiveData();
                Notebook.OnServerStopped();
                Tables.OnServerStopped();
                OnCareServerStopped();
                UpdateStatus();
            }
        }

        internal void OpenVerifiedSetup(VerifiedUpdate verified, FileStream lockedInstaller)
        {
            if (!CanInstallUpdate()) throw new InvalidOperationException("This is not a registered LuminaDB installation. Use the release page instead.");
            if (verified == null || lockedInstaller == null) throw new InvalidOperationException("No verified installer is ready.");
            var root = TrimPath(Paths.Root);
            if (root.IndexOf('"') >= 0) throw new InvalidOperationException("The setup path is invalid.");
            using (var process = Process.Start(new ProcessStartInfo
            {
                FileName = lockedInstaller.Name,
                Arguments = "/DIR=\"" + root + "\"",
                WorkingDirectory = Path.GetDirectoryName(lockedInstaller.Name),
                UseShellExecute = false
            }))
            {
                if (process == null) throw new IOException("Windows did not open the setup program.");
            }
            verified.RetainForInstaller();
        }
    }
}

