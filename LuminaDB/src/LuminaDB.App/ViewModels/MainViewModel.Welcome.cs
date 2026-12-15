using System;
using System.IO;
using System.Runtime.Serialization;
using System.Security;
using System.Windows;
using System.Windows.Input;
using LuminaDB.App.Views;

namespace LuminaDB.App.ViewModels
{
    public sealed partial class MainViewModel
    {
        private bool _welcomeOpen;
        private ICommand _showWelcomeTour;
        public ICommand ShowWelcomeTourCommand => _showWelcomeTour ??
            (_showWelcomeTour = new RelayCommand(() => ShowWelcomeTour(false), () => !_welcomeOpen && !_closing));

        internal void ShowWelcomeTour(bool automatic)
        {
            if (_welcomeOpen || _closing || (automatic && AppSettings.OnboardingSeen)) return;
            if (!(Application.Current.MainWindow is MainWindow owner) || !owner.IsVisible ||
                owner.WindowState == WindowState.Minimized || (Application.Current as App)?.Quitting == true) return;

            _welcomeOpen = true;
            CommandManager.InvalidateRequerySuggested();
            try
            {
                var panel = new WelcomeTourWindow { Owner = owner };
                panel.ShowDialog();
                if (!(Application.Current is App app) || !app.Quitting) RememberWelcomeTour();
            }
            finally
            {
                _welcomeOpen = false;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private void RememberWelcomeTour()
        {
            if (AppSettings.OnboardingSeen) return;
            AppSettings.OnboardingSeen = true;
            try { SaveSettings(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException || ex is SerializationException)
            { AppLog.Error("saving welcome tour preference", ex); }
        }
    }
}
