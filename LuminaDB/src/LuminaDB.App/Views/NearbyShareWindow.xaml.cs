using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LuminaDB.App.ViewModels;
using LuminaDB.Core;
using LuminaDB.Core.Web;
using Microsoft.Win32;

namespace LuminaDB.App.Views
{
    public partial class NearbyShareWindow : Window
    {
        private readonly MainViewModel _main;
        private readonly Func<NearbyShareService, Task> _addSelection;
        private readonly DispatcherTimer _clock;
        private string _inviteShown, _receivedSaveFolder;
        private bool _working, _closed, _pairConnecting;
        private string[] _inIds = Array.Empty<string>(), _outIds = Array.Empty<string>();

        internal NearbyShareWindow(MainViewModel main, string label, Func<NearbyShareService, Task> add)
        {
            _main = main;
            _addSelection = add;
            InitializeComponent();
            if (Environment.GetEnvironmentVariable("LUMINA_OFFSCREEN") == "1")
            {
                ShowActivated = false;
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = -18500;
                Top = 0;
            }
            var adapters = LanAddress.Find().Where(a => LanAddress.IsPrivate(a.Address)).ToList();
            Adapters.ItemsSource = adapters;
            SearchAdapter.ItemsSource = adapters;
            Adapters.SelectedIndex = SearchAdapter.SelectedIndex = 0;
            FindButton.IsEnabled = adapters.Count > 0;
            Duration.ItemsSource = new[] { 15, 30, 60 };
            Duration.SelectedIndex = 0;
            StartButton.IsEnabled = Adapters.SelectedItem != null;
            if (add != null)
            {
                SelectedPayload.Visibility = Visibility.Visible;
                SelectedName.Text = label;
            }
            if (Adapters.SelectedItem == null) Say("No private IPv4 address found. Connect to your trusted network and reopen this panel.");
            _clock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(650) };
            _clock.Tick += (_, __) => Refresh();
            _clock.Start();
            Closed += (_, __) => { _closed = true; _clock.Stop(); };
            Refresh();
        }

        private NearbyShareService Session => _main.Nearby;

        private void Refresh()
        {
            var session = Session;
            bool active = session?.Active == true;
            Setup.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
            Invite.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            PickButton.IsEnabled = TextButton.IsEnabled = PublishText.IsEnabled = PublishSelection.IsEnabled = active && !_working;
            AllowIncoming.IsEnabled = active;
            if (AllowIncoming.IsChecked != (active && session.Receiving)) AllowIncoming.IsChecked = active && session.Receiving;
            if (active)
            {
                var remaining = session.Remaining;
                ClockLine.Text = "Invite expires in " + (int)remaining.TotalMinutes + ":" + remaining.Seconds.ToString("00") + "  ·  same network";
                PairHost.Content = session.Pairing ? "Stop PC pairing" : "Enable PC pairing for 2 min";
                if (!session.Pairing) { PairCode.Text = ""; PairCode.Visibility = Visibility.Collapsed; }
                if (session.InviteUrl != _inviteShown)
                {
                    _inviteShown = session.InviteUrl;
                    var qr = ProjectsViewModel.RenderQr(_inviteShown);
                    // Integer-sized QR modules and quiet zone for reliable scanning.
                    double size = Math.Floor(156.0 / qr.Width) * qr.Width;
                    Qr.Width = Qr.Height = size;
                    Qr.Stretch = Stretch.Fill;
                    Qr.Source = qr;
                }
            }
            else if (_inviteShown != null)
            {
                _inviteShown = null;
                PairCode.Text = "";
                PairCode.Visibility = Visibility.Collapsed;
                Qr.Source = null;
                Say("Session ended. Start a new invite to share again.");
            }
            var sent = active ? session.Outgoing : Array.Empty<NearbyShareService.Item>();
            var incoming = active ? session.Incoming : Array.Empty<NearbyShareService.Item>();
            var outIds = sent.Select(x => x.Id).ToArray();
            var inIds = incoming.Select(x => x.Id).ToArray();
            if (!_outIds.SequenceEqual(outIds)) { SentList.ItemsSource = sent; _outIds = outIds; }
            if (!_inIds.SequenceEqual(inIds)) { IncomingList.ItemsSource = incoming; _inIds = inIds; }
        }

        private void Say(string message) => StatusLine.Text = message;

        private void StartSession(object sender, RoutedEventArgs e)
        {
            try
            {
                _main.StartNearby((LanAddress)Adapters.SelectedItem, (int)Duration.SelectedItem);
                Say("Invite open. If the phone cannot connect, check same Wi-Fi, client isolation and Windows private-network permissions.");
                Refresh();
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is SocketException || ex is System.Net.NetworkInformation.NetworkInformationException)
            { Say("Could not open Nearby Share: " + ex.Message); }
        }

        private void StopSession(object sender, RoutedEventArgs e)
        {
            if (Session?.Incoming.Length > 0 &&
                MessageBox.Show(this, "Discard all pending uploads and end the invite?", "End Nearby Share", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            _main.EndNearby();
            Refresh();
        }

        private void CopyInvite(object sender, RoutedEventArgs e)
        {
            if (!(Session?.Active ?? false)) return;
            try { Clipboard.SetText(Session.InviteUrl); Say("Invite copied. Give it only to the person you want to share with."); }
            catch (System.Runtime.InteropServices.ExternalException) { Say("Clipboard busy. Try again, or scan the QR code."); }
        }

        private void ShowPairCode(object sender, RoutedEventArgs e)
        {
            var session = Session;
            if (session?.Active != true) return;
            try
            {
                if (session.Pairing) { session.EndPairing(); Say("PC pairing is off. The regular invite still works."); }
                else
                {
                    PairCode.Text = session.EnablePairing();
                    PairCode.Visibility = Visibility.Visible;
                    var address = new Uri(session.InviteUrl).Authority;
                    Say("Tell the other PC to choose " + address + " and enter this code. It works once.");
                }
            }
            catch (Exception ex) when (ex is SocketException || ex is InvalidOperationException)
            { Say("PC discovery could not start. The QR code and copied link still work."); }
            Refresh();
        }

        private async void FindPeers(object sender, RoutedEventArgs e)
        {
            FindButton.IsEnabled = false;
            Peers.ItemsSource = null;
            Say("Looking for LuminaDB PCs with pairing enabled…");
            try
            {
                var peers = await NearbyShareService.FindPeersAsync(SearchAdapter.SelectedItem as LanAddress);
                if (_closed) return;
                Peers.ItemsSource = peers;
                Peers.SelectedIndex = peers.Length == 1 ? 0 : -1;
                Say(peers.Length == 0 ? "No PCs answered. Check the same network, or use the full invite link." :
                    "Match the address the other PC shows before entering its code.");
            }
            catch (Exception ex) when (ex is SocketException || ex is InvalidOperationException || ex is ArgumentException || ex is System.Net.NetworkInformation.NetworkInformationException)
            { if (!_closed) Say("Discovery unavailable on that adapter. Use the copied link instead."); }
            finally { if (!_closed) FindButton.IsEnabled = true; }
        }

        private async void ConnectPeer(object sender, RoutedEventArgs e)
        {
            if (_pairConnecting) return;
            _pairConnecting = true;
            try
            {
                string link = await NearbyShareService.PairWithPeerAsync(Peers.SelectedItem as NearbyShareService.Peer, ConnectCode.Text.Trim());
                if (_closed) return;
                ConnectCode.Clear();
                Process.Start(new ProcessStartInfo(link) { UseShellExecute = true });
                Say("Opened the other PC’s Nearby Share invite in your browser.");
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentException || ex is System.ComponentModel.Win32Exception)
            { if (!_closed) Say(ex.Message); }
            finally { _pairConnecting = false; }
        }

        private void ReceiveChanged(object sender, RoutedEventArgs e)
        {
            if (Session?.Active == true) Session.Receiving = AllowIncoming.IsChecked == true;
        }

        private void ShowText(object sender, RoutedEventArgs e)
        {
            TextEntry.Visibility = TextEntry.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            if (TextEntry.Visibility == Visibility.Visible) TextBody.Focus();
        }
        private async void AddText(object sender, RoutedEventArgs e)
        {
            string text = TextBody.Text;
            await AddAsync(session => { session.AddText("Shared note.txt", text); TextBody.Clear(); return Task.CompletedTask; });
        }
        private async void PickFile(object sender, RoutedEventArgs e)
        {
            var picker = new OpenFileDialog
            {
                Title = "Choose exactly what to share",
                CheckFileExists = true,
                Filter = "Supported exports (*.zip;*.sql;*.txt;*.csv;*.xlsx;*.png;*.svg;*.pdf;*.json;*.mmd)|*.zip;*.sql;*.txt;*.csv;*.xlsx;*.png;*.svg;*.pdf;*.json;*.mmd",
                InitialDirectory = _main.Paths.Exports
            };
            if (picker.ShowDialog(this) == true) await AddAsync(s => s.AddFileAsync(picker.FileName));
        }
        private async void AddSelected(object sender, RoutedEventArgs e) => await AddAsync(_addSelection);

        private async Task AddAsync(Func<NearbyShareService, Task> action)
        {
            var s = Session;
            if (_working || s?.Active != true || action == null) return;
            _working = true;
            Say("Preparing the item…");
            Refresh();
            try { await action(s); if (!_closed) Say("Added to the invite. Anyone with the link can retrieve it."); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is ArgumentException || ex is LuminaException || ex is MySqlConnector.MySqlException)
            { if (!_closed) Say(ex.Message); }
            finally { _working = false; if (!_closed) Refresh(); }
        }

        private void RemoveItem(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is NearbyShareService.Item item) Session?.Remove(item.Id);
            Refresh();
        }

        private void RejectFile(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is NearbyShareService.Item item) Session?.Reject(item.Id);
            Refresh();
        }

        internal static SaveFileDialog CreateReceiveSaveDialog(NearbyShareService.Item item, string lastFolder, string receivedFolder)
        {
            string ext = Path.GetExtension(item.Name);
            return new SaveFileDialog
            {
                Title = "Save received file",
                FileName = item.Name,
                DefaultExt = ext,
                Filter = ext.TrimStart('.').ToUpperInvariant() + " file (*" + ext + ")|*" + ext,
                AddExtension = true,
                CheckPathExists = true,
                OverwritePrompt = false, // Never overwrite. A collision leaves the received item pending.
                InitialDirectory = Directory.Exists(lastFolder) ? lastFolder :
                    Directory.Exists(receivedFolder) ? receivedFolder : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            };
        }

        private async void KeepFile(object sender, RoutedEventArgs e)
        {
            if (_working || !((sender as FrameworkElement)?.DataContext is NearbyShareService.Item item)) return;
            string saved;
            _working = true;
            try
            {
                var session = Session;
                if (session?.Active != true) throw new InvalidOperationException("The invite is no longer open.");
                var picker = CreateReceiveSaveDialog(item, _receivedSaveFolder, _main.ReceivedFolder);
                if (picker.ShowDialog(this) != true)
                {
                    Say("Not saved. The file stays pending.");
                    return;
                }
                string destination = picker.FileName;
                Say("Saving " + Path.GetFileName(destination) + "…");
                saved = await Task.Run(() => session.SaveReceivedAs(item.Id, destination));
                _receivedSaveFolder = Path.GetDirectoryName(saved);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is ArgumentException || ex is NotSupportedException)
            { if (!_closed) Say(ex.Message); return; }
            finally { _working = false; if (!_closed) Refresh(); }
            _main.Toast("Saved " + Path.GetFileName(saved) + ".");
            if (_closed) return;
            Say("Saved: " + Path.GetFileName(saved));
            if (!string.Equals(Path.GetExtension(saved), ".zip", StringComparison.OrdinalIgnoreCase) &&
                MessageBox.Show(this, "Open the saved file’s preview in Import? It won’t run unless you start an import.",
                    "Preview in Import", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
            { Close(); _main.OpenReceivedPreview(saved); }
        }
        private void ClosePanel(object sender, RoutedEventArgs e) => Close();
        private void OnKey(object sender, KeyEventArgs e) { if (e.Key == Key.Escape) { e.Handled = true; Close(); } }
    }
}
