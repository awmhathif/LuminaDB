using System;
using System.Diagnostics;
using System.ComponentModel;
using System.Windows.Automation;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Navigation;
using System.Windows.Threading;
using LuminaDB.App.ViewModels;
using LuminaDB.Core.Mail;

namespace LuminaDB.App.Views
{
    public partial class MailView : UserControl
    {
        private MailViewModel _vm;
        private MainViewModel _main;
        private WebBrowser _browser;
        private DispatcherOperation _queued;
        private DispatcherTimer _deadline;
        private MimeMessage _target;
        private bool _night;
        private string _state;

        public MailView()
        {
            InitializeComponent();
            DataContextChanged += (s, e) => { Attach(e.NewValue as MailViewModel); Render(); };
            Loaded += (s, e) =>
            {
                Attach(DataContext as MailViewModel);
                _main = Window.GetWindow(this)?.DataContext as MainViewModel;
                if (_main != null) _main.PropertyChanged += OnMainChanged;
                Palette.Changed -= Render;
                Palette.Changed += Render;
                Render();
            };
            IsVisibleChanged += (s, e) => { if (IsLoaded) Render(); };
            Unloaded += (s, e) =>
            {
                Palette.Changed -= Render;
                if (_main != null) _main.PropertyChanged -= OnMainChanged;
                _main = null;
                Attach(null);
                Reset();
            };
        }

        private void Attach(MailViewModel vm)
        {
            if (_vm == vm) return;
            if (_vm != null) _vm.HtmlChanged -= Render;
            _vm = vm;
            if (_vm != null) _vm.HtmlChanged += Render;
        }

        private void OnMainChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.HasSlip)) SetState(_state);
        }

        private void SetState(string state)
        {
            _state = state;
            HtmlSlot.Visibility = state == "ready" && !(_main?.HasSlip ?? false) ? Visibility.Visible : Visibility.Hidden;
            HtmlLoading.Visibility = state == "loading" ? Visibility.Visible : Visibility.Collapsed;
            HtmlFallback.Visibility = state == "fallback" ? Visibility.Visible : Visibility.Collapsed;
        }

        private void DropBrowser()
        {
            _deadline?.Stop();
            _deadline = null;
            var browser = _browser;
            if (browser == null) return;
            _browser = null;
            HtmlSlot.Child = null;
            browser.Dispose();
        }

        private void Reset()
        {
            _queued?.Abort();
            _queued = null;
            _target = null;
            SetState(null);
            DropBrowser();
        }

        private bool CanPreview(MimeMessage message) => message != null && IsLoaded && IsVisible &&
            _vm?.Message == message && _vm.IsHtml && _vm.HasHtml;

        private void Render()
        {
            if (!IsLoaded) return;
            var target = _vm?.Message;
            if (!CanPreview(target))
            {
                Reset();
                return;
            }
            if (_target == target && _night == Palette.Night && _state != null) return;

            Reset();
            _target = target;
            _night = Palette.Night;
            SetState("loading");
            // Background priority lets the inbox and loading panel finish their first WPF render
            // before we create the native web window. Plain text never creates that window.
            _queued = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => LoadPreview(target)));
        }

        private void LoadPreview(MimeMessage target)
        {
            _queued = null;
            if (!CanPreview(target) || _target != target) return;
            WebBrowser browser = null;
            try
            {
                string html = MailPreviewHtml.Render(target.DisplayHtml(), Css("Paper3"), Css("Ink"), Css("Ink2"), Css("Blue"), Css("Rule"));
                browser = new WebBrowser();
                _browser = browser;
                AutomationProperties.SetName(browser, "Formatted mail preview");
                bool loaded = false;
                browser.Navigating += (s, e) =>
                {
                    if (!loaded && (e.Uri == null || e.Uri.OriginalString == "about:blank")) return;
                    e.Cancel = true;
                    if (loaded && browser == _browser && CanPreview(target) &&
                        MailPreviewHtml.TryOpenLink(e.Uri?.OriginalString, out var address))
                    {
                        try { Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
                        catch (Exception ex) { AppLog.Error("opening a mail link failed", ex); }
                    }
                };
                browser.LoadCompleted += (s, e) =>
                {
                    if (loaded || browser != _browser || !CanPreview(target)) return;
                    loaded = true;
                    _deadline?.Stop();
                    _deadline = null;
                    SetState("ready");
                };
                HtmlSlot.Child = browser;
                _deadline = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
                _deadline.Tick += (s, e) =>
                {
                    if (_browser == browser) Fallback();
                };
                _deadline.Start();
                browser.NavigateToString(html);
            }
            catch (Exception ex)
            {
                AppLog.Error("mail preview failed", ex);
                Fallback();
            }
        }

        private void Fallback()
        {
            SetState("fallback");
            DropBrowser();
        }

        private string Css(string key)
        {
            if (!(TryFindResource(key) is SolidColorBrush brush)) return null;
            var c = brush.Color;
            return string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B);
        }

    }
}
