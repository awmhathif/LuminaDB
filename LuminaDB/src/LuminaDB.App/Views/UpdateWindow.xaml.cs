using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using LuminaDB.App.ViewModels;
using LuminaDB.Core;

namespace LuminaDB.App.Views
{
    public partial class UpdateWindow : Window
    {
        private readonly MainViewModel _main;
        private readonly UpdateService _service;
        private readonly UpdateRelease _release;
        private readonly string _installer;
        private readonly string _blockedReason;
        private CancellationTokenSource _operation;
        private VerifiedUpdate _verified;
        private bool _closed;

        internal UpdateWindow(MainViewModel main, UpdateService service, UpdateRelease release, string installer)
        {
            _main = main;
            _service = service;
            _release = release;
            _installer = installer;
            InitializeComponent();
            if (Environment.GetEnvironmentVariable("LUMINA_OFFSCREEN") == "1")
            {
                ShowActivated = false;
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = -18800;
                Top = 0;
            }
            if (!_service.HasTrustedKey) _blockedReason = "This build has no trusted release key. In-app installation is off.";
            else if (!_main.CanInstallUpdate()) _blockedReason = "This is a development or portable copy. In-app installation is off.";
            else if (_installer == null || !_release.HasInstaller(_installer)) _blockedReason = "This release has no signed installer for this version of Windows.";
            Headline.Text = "LuminaDB " + release.Version.ToString(3) + " is available";
            Details.Text = "Installed version: " + SettingsViewModel.AppVersion +
                (_installer == null ? "." : "  ·  " + _installer);
            Notes.Text = string.IsNullOrEmpty(release.Notes) ? "No notes were included. See the release page for details." : release.Notes;
            StateLine.Text = _blockedReason ?? "Nothing installs automatically. First download and verify setup, then decide whether to open it.";
            Closed += (_, __) =>
            {
                _closed = true;
                _operation?.Cancel();
                _verified?.Dispose();
            };
            Refresh();
        }

        private void Refresh()
        {
            bool busy = _operation != null;
            DownloadButton.Visibility = _blockedReason == null && _verified == null ? Visibility.Visible : Visibility.Collapsed;
            DownloadButton.IsEnabled = !busy;
            InstallButton.Visibility = _verified != null ? Visibility.Visible : Visibility.Collapsed;
            InstallButton.IsEnabled = !busy;
            DownloadProgress.Visibility = busy && _verified == null ? Visibility.Visible : Visibility.Collapsed;
            CloseButton.Content = busy ? "Cancel" : "Close";
            SkipButton.IsEnabled = !busy;
        }

        private async void Download(object sender, RoutedEventArgs e)
        {
            if (_blockedReason != null || _operation != null || _verified != null) return;
            var cts = new CancellationTokenSource();
            _operation = cts;
            DownloadProgress.IsIndeterminate = true;
            StateLine.Text = "Verifying the publisher’s signed release…";
            Refresh();
            try
            {
                var progress = new Progress<int>(p =>
                {
                    if (_closed || _operation != cts) return;
                    DownloadProgress.IsIndeterminate = false;
                    DownloadProgress.Value = p;
                    StateLine.Text = "Downloading installer · " + p + "%";
                });
                var verified = await _service.DownloadAsync(_release, _installer, _main.Paths.Temp, progress, cts.Token);
                if (_closed || cts.IsCancellationRequested) { verified.Dispose(); return; }
                _verified = verified;
                StateLine.Text = "Verified. Opening setup first stops the local servers. Setup will still ask before installing.";
            }
            catch (Exception ex) when (MainViewModel.IsUpdateFailure(ex))
            {
                if (!_closed) StateLine.Text = cts.IsCancellationRequested ? "Download canceled. Nothing installed." :
                    ex is InvalidDataException || ex is UpdateFeedException ? ex.Message : "The download could not be verified or saved. Nothing installed.";
            }
            finally
            {
                _operation = null;
                cts.Dispose();
                if (!_closed) Refresh();
            }
        }

        private async void Install(object sender, RoutedEventArgs e)
        {
            if (_operation != null || _verified == null) return;
            if (MessageBox.Show(this, "Open the verified LuminaDB installer? Save your work first. This will stop the local servers now. Setup will close LuminaDB before replacing files. Your databases, projects, and settings are kept.",
                "Open verified installer", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            var verified = _verified;
            var cts = new CancellationTokenSource();
            _operation = cts;
            StateLine.Text = "Rechecking the downloaded file…";
            Refresh();
            try
            {
                using (var locked = await Task.Run(verified.OpenVerifiedInstaller))
                {
                    if (_closed || cts.IsCancellationRequested) return;
                    StateLine.Text = "Preparing the backup and stopping the local servers…";
                    await _main.PrepareUpdateServersAsync(cts.Token);
                    if (_closed || cts.IsCancellationRequested) return;
                    _main.OpenVerifiedSetup(verified, locked);
                }
                Close();
            }
            catch (Exception ex) when (MainViewModel.IsUpdateFailure(ex))
            {
                if (!_closed)
                {
                    verified.Dispose();
                    _verified = null;
                    StateLine.Text = "Installer not opened: " + ex.Message;
                }
            }
            finally
            {
                _operation = null;
                cts.Dispose();
                if (!_closed) Refresh();
            }
        }

        private void OpenRelease(object sender, RoutedEventArgs e) => _main.OpenLink(_release.Page.AbsoluteUri);
        private void Skip(object sender, RoutedEventArgs e)
        {
            if (_main.SkipUpdate(_release)) Close();
            else StateLine.Text = "Could not save your skip preference.";
        }
        private void ClosePanel(object sender, RoutedEventArgs e) => Close();
    }
}
