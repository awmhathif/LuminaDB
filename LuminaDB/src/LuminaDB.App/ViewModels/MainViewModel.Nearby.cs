using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using LuminaDB.App.Views;
using LuminaDB.Core;
using LuminaDB.Core.Projects;
using LuminaDB.Core.Web;
using System.Threading.Tasks;

namespace LuminaDB.App.ViewModels
{
    public sealed partial class MainViewModel
    {
        private NearbyShareService _nearby;
        private DispatcherTimer _nearbyClock;
        private readonly HashSet<string> _seenNearbyFiles = new HashSet<string>();
        private ICommand _nearbyShareCommand, _nearbyReceivedCommand;
        public ICommand NearbyShareCommand => _nearbyShareCommand ?? (_nearbyShareCommand = new RelayCommand(() => OpenNearby()));
        public ICommand NearbyReceivedCommand => _nearbyReceivedCommand ?? (_nearbyReceivedCommand = new RelayCommand(ShowReceivedFolder));
        internal NearbyShareService Nearby => _nearby;
        internal string ReceivedFolder => Path.Combine(Paths.Root, "received");

        internal void OpenNearby(string selected = null, Func<NearbyShareService, Task> add = null)
        {
            var owner = Application.Current.MainWindow;
            if (owner == null || !owner.IsVisible) return;
            var panel = new NearbyShareWindow(this, selected, add) { Owner = owner };
            panel.ShowDialog();
        }

        internal void StartNearby(LanAddress adapter, int minutes)
        {
            EndNearby();
            _nearby = NearbyShareService.Start(adapter, minutes);
            _nearbyClock = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = TimeSpan.FromSeconds(1) };
            _nearbyClock.Tick += NearbyPulse;
            _nearbyClock.Start();
        }

        private void NearbyPulse(object sender, EventArgs e)
        {
            if (_nearby?.Active != true)
            {
                EndNearby();
                Toast("Nearby Share ended. Unaccepted files were discarded.");
                return;
            }
            var current = new HashSet<string>(_nearby.Incoming.Select(i => i.Id));
            _seenNearbyFiles.IntersectWith(current);
            if (current.Except(_seenNearbyFiles).Any()) Toast("File received. Open Nearby Share to review it.");
            _seenNearbyFiles.UnionWith(current);
        }

        internal void EndNearby()
        {
            if (_nearbyClock != null)
            {
                _nearbyClock.Stop();
                _nearbyClock.Tick -= NearbyPulse;
                _nearbyClock = null;
            }
            _nearby?.Dispose();
            _nearby = null;
            _seenNearbyFiles.Clear();
        }

        internal void OpenReceivedPreview(string path)
        {
            if (Import.PreviewReceived(path)) Select("import");
            else Toast("Import is busy or this file type has no preview. The file stays in Received.");
        }

        private void ShowReceivedFolder()
        {
            try
            {
                Directory.CreateDirectory(ReceivedFolder);
                Process.Start(new ProcessStartInfo(ReceivedFolder) { UseShellExecute = true });
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.ComponentModel.Win32Exception)
            { Toast("Could not show Received: " + ex.Message); }
        }

        internal void ShareNearbyFile(string file)
        {
            if (string.IsNullOrEmpty(file) || !File.Exists(file)) { Toast("The export is not available. Create it first."); return; }
            OpenNearby("Selected file: " + Path.GetFileName(file), s => s.AddFileAsync(file));
        }

        internal void ShareNearbySql(string sql) =>
            OpenNearby("Selected SQL text. Review the selection for secrets before sharing.", s =>
            {
                s.AddText("Notebook selection.sql", sql);
                return Task.CompletedTask;
            });

        internal void ShareNearbyDatabase(string name)
        {
            OpenNearby("Database dump: " + name + ". This includes its records, not just its structure.", async s =>
            {
                var label = new string(name.Select(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_').Take(80).ToArray()) + ".sql";
                var temp = Path.Combine(Paths.Temp, "nearby-" + Guid.NewGuid().ToString("N") + ".sql");
                try
                {
                    if (!IsRunning) throw new InvalidOperationException("Start MariaDB before making a dump.");
                    await DatabaseDumper.DumpAsync(Server, name, temp);
                    await s.AddFileAsync(temp, label);
                }
                finally { TryDeleteNearbyTemp(temp); TryDeleteNearbyTemp(temp + ".part"); }
            });
        }

        internal void ShareNearbyProject(Project project, bool includeDatabase, string studentId)
        {
            OpenNearby("Build a fresh Share Pack for " + project.Name + ". " +
                (includeDatabase ? "It can contain its database records. " : "Code only while MariaDB is off. ") +
                "Common credential files are skipped; check your project for hard-coded secrets.", async s =>
            {
                var dir = Path.Combine(Paths.Temp, "nearby-pack-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                var expected = Path.Combine(dir, ProjectArchive.PackName(studentId, project.Name, DateTime.Now));
                string built = null;
                try
                {
                    var archive = new ProjectArchive(Paths);
                    built = await archive.BuildSubmissionPackAsync(project, includeDatabase && IsRunning ? Server : null, studentId, false, exportDirectory: dir);
                    await s.AddFileAsync(built);
                }
                finally
                {
                    TryDeleteNearbyTemp(expected + ".part");
                    if (built != null) TryDeleteNearbyTemp(built);
                    try { Directory.Delete(dir); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            });
        }

        internal void ShareNearbyDemo(string project)
        {
            var demo = Web?.Demo;
            if (demo == null || demo.Project != project) { Toast("Start Demo mode for this project first."); return; }
            OpenNearby("Live Demo link for " + project + ". It still follows the Demo’s own expiry.", s =>
            {
                if (Web?.Demo?.Url != demo.Url) throw new InvalidOperationException("That demo has stopped or changed.");
                s.AddText("Live Demo link.txt", demo.Url);
                return Task.CompletedTask;
            });
        }

        private static void TryDeleteNearbyTemp(string file)
        {
            try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
